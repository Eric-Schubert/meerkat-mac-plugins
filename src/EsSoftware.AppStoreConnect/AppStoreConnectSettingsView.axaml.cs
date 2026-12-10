using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace EsSoftware.AppStoreConnect;

public partial class AppStoreConnectSettingsView : UserControl
{
    private static readonly FilePickerFileType KeyFile = new("App Store Connect key") { Patterns = ["*.p8"] };

    public AppStoreConnectSettingsView() => InitializeComponent();

    private async void OnChooseKeyFile(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not AppStoreConnectSettingsViewModel viewModel || TopLevel.GetTopLevel(this)?.StorageProvider is not { CanOpen: true } storage)
        {
            return;
        }

        try
        {
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Choose the key file",
                AllowMultiple = false,
                FileTypeFilter = [KeyFile, FilePickerFileTypes.All],
            });
            if (files.Count == 0)
            {
                return;
            }

            var file = files[0];
            await using var stream = await file.OpenReadAsync();
            using var reader = new StreamReader(stream);
            var buffer = new char[AppStoreConnectSettingsViewModel.MaxKeyFileLength + 1];
            var read = await reader.ReadBlockAsync(buffer.AsMemory());
            viewModel.UseKeyFile(file.Name, new string(buffer, 0, read));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            viewModel.ShowKeyMessage($"The file could not be read: {exception.Message}", isError: true);
        }
    }
}
