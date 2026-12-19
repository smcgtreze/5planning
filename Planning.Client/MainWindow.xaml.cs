using System.IO;
using System.Text.Json;
using System.Windows;
using Grpc.Core;
using Planning.Client.Services;

namespace Planning.Client;

public partial class MainWindow : Window
{
    private readonly PlanningGrpcClient? _client;
    private readonly string? _configurationError;

    public MainWindow()
    {
        InitializeComponent();

        try
        {
            var settingsPath = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
            using var settings = JsonDocument.Parse(File.ReadAllText(settingsPath));
            if (!settings.RootElement.TryGetProperty("ServerAddress", out var addressValue) ||
                addressValue.ValueKind != JsonValueKind.String)
            {
                throw new InvalidDataException("appsettings.json must define a string ServerAddress.");
            }

            var address = addressValue.GetString();
            if (string.IsNullOrWhiteSpace(address) ||
                !Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                throw new InvalidDataException(
                    "ServerAddress must be an absolute http:// or https:// URI.");
            }

            EndpointText.Text = $"Server: {uri}";
            _client = new PlanningGrpcClient(uri);
        }
        catch (IOException exception)
        {
            _configurationError = exception.Message;
        }
        catch (JsonException exception)
        {
            _configurationError = $"appsettings.json is invalid: {exception.Message}";
        }

        if (_configurationError is not null)
        {
            ShowStatus("Configuration error", _configurationError);
        }
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        await CheckConnectionAsync();
    }

    private async void RetryConnection_Click(object sender, RoutedEventArgs e)
    {
        await CheckConnectionAsync();
    }

    private void Window_Closed(object? sender, EventArgs e)
    {
        _client?.Dispose();
    }

    private async Task CheckConnectionAsync()
    {
        if (_configurationError is not null || _client is null)
        {
            return;
        }

        RetryConnectionButton.IsEnabled = false;
        ShowStatus("Connecting...", "Requesting server information.");

        try
        {
            var serverInfo = await _client.GetServerInfoAsync();
            ShowStatus(
                "Connected",
                $"{serverInfo.Name} (version {serverInfo.Version})");
        }
        catch (RpcException exception)
        {
            var details = string.IsNullOrWhiteSpace(exception.Status.Detail)
                ? "The server did not respond. Check that the C++ gRPC server is running."
                : exception.Status.Detail;
            ShowStatus($"Connection failed ({exception.StatusCode})", details);
        }
        finally
        {
            RetryConnectionButton.IsEnabled = true;
        }
    }

    private void ShowStatus(string status, string details)
    {
        StatusText.Text = status;
        DetailsText.Text = details;
    }
}