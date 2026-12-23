using System.Drawing;
using System.Windows.Forms;

namespace CapVideo.Services;

/// <summary>
/// Abre a janela nativa "Selecionar pasta" do Windows. Funciona porque o servidor roda na mesma máquina
/// que o navegador. A janela precisa de uma thread STA própria.
/// </summary>
public sealed class FolderPicker
{
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);

    /// <returns>A pasta escolhida, ou null se o usuário cancelou.</returns>
    public async Task<string?> PickAsync(string? initialFolder)
    {
        await _oneAtATime.WaitAsync();
        try
        {
            var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                try
                {
                    tcs.SetResult(ShowDialog(initialFolder));
                }
                catch (Exception ex)
                {
                    tcs.SetException(ex);
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
            return await tcs.Task;
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    private static string? ShowDialog(string? initialFolder)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();

        // Janela invisível "sempre no topo" como dona do diálogo, para ele não abrir atrás do navegador.
        using var owner = new Form
        {
            TopMost = true,
            ShowInTaskbar = false,
            FormBorderStyle = FormBorderStyle.None,
            StartPosition = FormStartPosition.CenterScreen,
            Size = new Size(1, 1),
            Opacity = 0,
        };
        owner.Show();
        owner.Activate();

        using var dialog = new FolderBrowserDialog
        {
            Description = "Escolha a pasta onde as gravações serão salvas",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true,
        };
        if (!string.IsNullOrWhiteSpace(initialFolder) && Directory.Exists(initialFolder))
            dialog.InitialDirectory = initialFolder;

        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.SelectedPath : null;
    }
}
