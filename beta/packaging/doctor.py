#!/usr/bin/env python3
"""Read-only BC-250 checks shared by first launch and the diagnostic command."""
import ctypes
import fcntl
import json
import os
import platform
import re
import struct
import subprocess
import sys
from pathlib import Path

BUNDLE = Path(__file__).resolve().parent
BC250 = {'0x13fe', '0x13f9', '0x13da'}


def read(path):
    try:
        return Path(path).read_text().strip()
    except OSError:
        return ''


def command(*args, timeout=4):
    try:
        result = subprocess.run(args, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
                                check=True, text=True, timeout=timeout)
        return result.stdout.strip()
    except (OSError, subprocess.SubprocessError):
        return ''


def drm_probe(node):
    with open(node, 'r+b', buffering=0) as device:
        drm = ctypes.CDLL('libdrm.so.2')
        drm.drmGetCap.argtypes = [ctypes.c_int, ctypes.c_uint64, ctypes.POINTER(ctypes.c_uint64)]
        result = {}
        for key, capability in (('syncobj', 0x13), ('syncobj_timeline', 0x14)):
            value = ctypes.c_uint64()
            result[key] = bool(value.value) if drm.drmGetCap(device.fileno(), capability, ctypes.byref(value)) == 0 else None
        return result


def kfd_version():
    with open('/dev/kfd', 'r+b', buffering=0) as device:
        # AMDKFD_IOC_GET_VERSION on x86-64, returning two u32 fields.
        value = fcntl.ioctl(device.fileno(), 0x80084b01, bytes(8))
        return '%d.%d' % struct.unpack('=II', value)


def startup_evidence(log_dir):
    patterns = re.compile(r'GEM_VA2|VA_DEFER requested|explicit sync|defer.*TLB|PRT remainder|KFD queue|\bEOP\b', re.I)
    try:
        logs = sorted(log_dir.glob('*.log'), key=lambda path: path.stat().st_mtime, reverse=True)
        for log in logs[:5]:
            with log.open('rb') as stream:
                lines = stream.read(1024 * 1024).decode(errors='replace').splitlines()
            matches = [line.strip() for line in lines if patterns.search(line)]
            if matches:
                return {'log': log.name, 'messages': matches[:30]}
    except OSError:
        pass
    return None


def report():
    state = Path(os.environ.get('KYTYPS5_STATE_ROOT') or
                 Path(os.environ.get('XDG_STATE_HOME') or Path.home() / '.local/state') / 'KytyPS5-Beta')
    data_root = Path(os.environ.get('KYTYPS5_DATA_ROOT') or
                     Path(os.environ.get('XDG_DATA_HOME') or Path.home() / '.local/share') / 'KytyPS5-Beta')
    data = {'version': read(BUNDLE / 'VERSION'), 'os': read('/etc/os-release'), 'kernel': platform.release(),
            'architecture': platform.machine(), 'checks': [], 'notes': [], 'warnings': []}

    def check(name, ok, detail):
        data['checks'].append({'name': name, 'ok': bool(ok), 'detail': detail})

    libc = ctypes.CDLL(None)
    libc.gnu_get_libc_version.restype = ctypes.c_char_p
    version = libc.gnu_get_libc_version().decode()
    data['glibc'] = version
    check('glibc >= 2.38 for the consolidated core', tuple(map(int, version.split('.')[:2])) >= (2, 38), version)
    flags = next((line.split(':', 1)[1].split() for line in read('/proc/cpuinfo').splitlines()
                  if line.startswith('flags')), [])
    required = {'avx', 'avx2', 'bmi1', 'bmi2', 'fma', 'f16c', 'movbe', 'abm', 'xsave', 'sse4_2'}
    missing = required.difference(flags)
    check('x86-64-v3 CPU', not missing, ', '.join(sorted(missing)) if missing else 'Available')
    data['cpu'] = {'available_logical_cpus': len(os.sched_getaffinity(0)), 'flags': flags}
    data['memory'] = [line for line in read('/proc/meminfo').splitlines()
                      if line.startswith(('MemTotal:', 'MemAvailable:', 'SwapTotal:', 'SwapFree:'))]
    data['swap'] = {'devices': read('/proc/swaps').splitlines()[1:],
                    'zswap': read('/sys/module/zswap/parameters/enabled'),
                    'zswap_shrinker': read('/sys/module/zswap/parameters/shrinker_enabled'),
                    'zram': [node.name for node in Path('/sys/block').glob('zram*')]}
    data['schedulers'] = {'sched_ext': read('/sys/kernel/sched_ext/state'),
                          'active_scx': read('/sys/kernel/sched_ext/root/ops'),
                          'policies': [name.removeprefix('SCHED_') for name in
                                       ('SCHED_OTHER', 'SCHED_BATCH', 'SCHED_IDLE', 'SCHED_FIFO', 'SCHED_RR')
                                       if hasattr(os, name)]}

    devices = []
    for path in sorted(Path('/sys/class/drm').glob('renderD*')):
        device = path / 'device'
        uid = read(device / 'device')
        node = {'node': '/dev/dri/' + path.name, 'vendor': read(device / 'vendor'), 'device': uid,
                'driver': (device / 'driver').resolve().name if (device / 'driver').is_symlink() else None,
                'memory_bytes': {key: int(value) for key in ('vram', 'gtt', 'vis_vram')
                                 if (value := read(device / f'mem_info_{key}_total')).isdigit()}}
        try:
            node['drm'] = drm_probe(node['node'])
        except OSError as error:
            node['error'] = str(error)
        devices.append(node)
    data['render_devices'] = devices
    bc250 = [node for node in devices if node['vendor'] == '0x1002' and node['device'] in BC250]
    check('BC-250 GPU', bc250, ', '.join(node['node'] + ' ' + node['device'] for node in bc250) or 'No BC-250 render node')
    check('BC-250 DRM open', any('drm' in node for node in bc250),
          'Open /dev/dri/renderD* with read/write access. Check render-device permissions if this fails.')
    try:
        data['kfd_version'] = kfd_version()
        check('KFD ioctl', True, data['kfd_version'])
    except OSError as error:
        check('KFD ioctl', False, f'{error}. Check AMDGPU/KFD support and /dev/kfd permissions.')
    kfd_topology = []
    for path in sorted(Path('/sys/class/kfd/kfd/topology/nodes').glob('*/properties')):
        props = dict(line.split(maxsplit=1) for line in read(path).splitlines() if len(line.split()) >= 2)
        simds = int(props.get('simd_count', 0))
        per_cu = int(props.get('simd_per_cu', 0))
        if simds and per_cu:
            kfd_topology.append({'node': path.parent.name, 'active_compute_units': simds // per_cu,
                                 'gfx_target_version': props.get('gfx_target_version'),
                                 'render_minor': props.get('drm_render_minor'),
                                 'queues': {key: props[key] for key in ('max_queues', 'num_cp_queues') if key in props}})
    data['kfd_topology'] = kfd_topology
    data['driver_parameters'] = {name: value for name in
        ('sched_policy', 'vm_update_mode', 'cwsr_enable', 'bc250_gfx_queues', 'bc250_gfx_eop_events',
         'bc250_mtype_rw', 'bc250_prt_remainder', 'bc250_va_defer_tlb_flush', 'bc250_tlb_flush_type')
        if (value := read(Path('/sys/module/amdgpu/parameters') / name))}
    vulkan = command('vulkaninfo', '--summary')
    data['vulkan'] = [line.strip() for line in vulkan.splitlines()
                       if re.match(r'^\s*(Vulkan Instance Version|deviceName|driverName|driverInfo|apiVersion)', line)]
    if not data['vulkan']:
        data['notes'].append('Vulkan device probe unavailable. Use host vulkaninfo --summary to check RADV.')
    data['startup_evidence'] = startup_evidence(state / 'logs')
    if not data['startup_evidence']:
        data['notes'].append('GEM_VA2, deferred TLB flushing, EOP and PRT initialization are probed by the core at game startup. No startup evidence is available.')
    data['display'] = {'wayland': bool(os.environ.get('WAYLAND_DISPLAY')), 'x11': bool(os.environ.get('DISPLAY')),
                       'gamescope': bool(os.environ.get('GAMESCOPE_WAYLAND_DISPLAY') or
                                         os.environ.get('XDG_CURRENT_DESKTOP', '').lower() == 'gamescope'),
                       'outputs': command('wlr-randr', '--json') if os.environ.get('WAYLAND_DISPLAY') else '',
                       'xrandr': command('xrandr', '--current') if os.environ.get('DISPLAY') else ''}
    if os.environ.get('DISPLAY'):
        data['display']['gamescope_hdr'] = command('xprop', '-root', 'GAMESCOPE_DISPLAY_HDR_ENABLED')
    data['audio'] = command('pactl', 'list', 'short', 'sinks') or read('/proc/asound/cards')
    zswap_helper = {'installed': Path('/run/kyty-zswap-helper/control.sock').is_socket()}
    if (BUNDLE / 'bin/kyty-zswap-lease').is_file():
        probe = command(str(BUNDLE / 'bin/kyty-zswap-lease'), '--status')
        if probe:
            try:
                zswap_helper = json.loads(probe)
            except ValueError:
                pass
    data['optional'] = {'gpu_helper': Path('/run/kyty-lodhw.sock').is_socket(),
                        'zswap_helper': zswap_helper,
                        'proton': (data_root / 'upscalers/proton/bin/wine').is_file(),
                        'hlx_fsr4': (data_root / 'upscalers/dlls/hlx/amd_fidelityfx_upscaler_vk.dll').is_file(),
                        'hlx_dlss': (data_root / 'upscalers/dlls/hlx-dlss/helixsr.dll').is_file(),
                        'lossless_import': (data_root / 'lossless/Lossless.dll').is_file()}
    data['notes'].append('SDL reports controller and audio availability in the launcher Audio & Controller settings.')
    data['ok'] = all(item['ok'] for item in data['checks'])
    return data


if __name__ == '__main__':
    data = report()
    if '--json' in sys.argv:
        print(json.dumps(data, indent=2))
    else:
        print('KytyPS5 Native BC-250 ' + data['version'])
        for item in data['checks']:
            print(('PASS ' if item['ok'] else 'FAIL ') + item['name'] + ': ' + item['detail'])
        for key in ('cpu', 'memory', 'swap', 'schedulers', 'render_devices', 'kfd_topology', 'driver_parameters',
                    'vulkan', 'display', 'audio', 'optional', 'startup_evidence'):
            print(key.replace('_', ' ') + ': ' + json.dumps(data[key], ensure_ascii=False))
        for note in data['notes']:
            print('INFO ' + note)
    sys.exit(0 if data['ok'] else 1)
