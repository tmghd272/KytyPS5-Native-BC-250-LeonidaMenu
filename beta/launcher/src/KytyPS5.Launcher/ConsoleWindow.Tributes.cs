using System.Diagnostics;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace KytyPS5;

internal sealed partial class ConsoleWindow
{
    private void ShowSoftwareCredits()
    {
        var credits = BeginModal("Software credits & licenses",
            "KytyPS5 and the KytyPS5-Native upstream are credited in the formal runtime inventory. " +
            "Copyright notices and license texts ship in the application’s licenses directory.");
        var directory = System.IO.Path.Combine(ImplementationSettings.BundleRoot, "licenses");
        var inventory = new[] { "THIRD-PARTY.md", "README.md" }
            .Select(name => System.IO.Path.Combine(directory, name)).FirstOrDefault(File.Exists);
        if (inventory is not null)
            ModalButtons(credits, ("Formal attribution", () => OpenCreditLink(new Uri(inventory))));
        ModalButtons(credits, ("Licenses directory", () => OpenCreditLink(new Uri(directory))), ("Back", CloseModal));
        Focus(_modalRows[0][0]);
    }

    private void OpenCreditLink(Uri uri)
    {
        try { Process.Start(new ProcessStartInfo(uri.IsFile ? uri.LocalPath : uri.AbsoluteUri) { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        { Message("Could not open link", e.Message); }
    }
}
