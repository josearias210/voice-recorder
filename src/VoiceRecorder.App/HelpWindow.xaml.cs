using System.Diagnostics;
using System.IO;
using System.Windows;

namespace VoiceRecorder.App;

public partial class HelpWindow : Window
{
    public HelpWindow()
    {
        InitializeComponent();
        ServerPath.Text = Path.Combine(AppContext.BaseDirectory, "mcp", "VoiceRecorder.Mcp.exe");
    }

    private void OpenGuide_Click(object sender, RoutedEventArgs e)
    {
        const string url = "https://github.com/josearias210/voice-recorder/blob/main/mcp/README.md";
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            System.Windows.MessageBox.Show(this, url, "Dirección de la guía");
        }
    }
}
