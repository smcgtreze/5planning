using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Grpc.Core;
using Planning.Client.Services;
using Planning.Contracts;

namespace Planning.Client;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<Stop> _stops = [];
    private readonly ObservableCollection<Driver> _drivers = [];
    private readonly ObservableCollection<Vehicle> _vehicles = [];
    private readonly ICollectionView _stopsView;
    private readonly ICollectionView _driversView;
    private readonly ICollectionView _vehiclesView;
    private readonly PlanningGrpcClient? _client;
    private readonly string? _configurationError;
    private bool _isConnected;

    public MainWindow()
    {
        InitializeComponent();

        _stopsView = CollectionViewSource.GetDefaultView(_stops);
        _driversView = CollectionViewSource.GetDefaultView(_drivers);
        _vehiclesView = CollectionViewSource.GetDefaultView(_vehicles);
        _stopsView.Filter = FilterStop;
        _driversView.Filter = FilterDriver;
        _vehiclesView.Filter = FilterVehicle;
        StopsGrid.ItemsSource = _stopsView;
        DriversGrid.ItemsSource = _driversView;
        VehiclesGrid.ItemsSource = _vehiclesView;

        StopTypeBox.ItemsSource = Enum.GetValues<StopType>();
        VehicleTypeBox.ItemsSource = Enum.GetValues<VehicleType>();
        VehicleSeasonBox.ItemsSource = Enum.GetValues<ProductiveSeason>();
        VehicleFuelBox.ItemsSource = Enum.GetValues<FuelType>();
        StopTypeBox.SelectedIndex = 0;
        VehicleTypeBox.SelectedIndex = 0;
        VehicleSeasonBox.SelectedIndex = 0;
        VehicleFuelBox.SelectedIndex = 0;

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

            _client = new PlanningGrpcClient(uri);
            StatusText.Text = $"Server: {uri}";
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
            StatusText.Text = "Configuration error";
            DetailsText.Text = _configurationError;
        }

        ResetStopForm();
        ResetDriverForm();
        ResetVehicleForm();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        await ConnectAndLoadAsync();
    }

    private void Window_Closed(object? sender, EventArgs e)
    {
        _client?.Dispose();
    }

    private async void RefreshAll_Click(object sender, RoutedEventArgs e)
    {
        await ConnectAndLoadAsync();
    }

    private async Task ConnectAndLoadAsync()
    {
        if (_configurationError is not null || _client is null)
            return;

        _isConnected = false;
        await ExecuteAsync("Connecting...", async () =>
        {
            var serverInfo = await _client.GetServerInfoAsync();
            _isConnected = true;
            StatusText.Text = $"Connected to {serverInfo.Name} ({serverInfo.Version})";
            await LoadAllAsync();
        });
    }

    private async Task LoadAllAsync()
    {
        if (_client is null)
            return;

        await ExecuteAsync("Loading records...", async () =>
        {
            var stopsTask = _client.ListStopsAsync();
            var driversTask = _client.ListDriversAsync();
            var vehiclesTask = _client.ListVehiclesAsync();
            await Task.WhenAll(stopsTask, driversTask, vehiclesTask);

            ReplaceItems(_stops, stopsTask.Result.Stops);
            ReplaceItems(_drivers, driversTask.Result.Drivers);
            ReplaceItems(_vehicles, vehiclesTask.Result.Vehicles);
            RefreshFilters();
            DetailsText.Text = $"Loaded {_stops.Count} stops, {_drivers.Count} drivers, and {_vehicles.Count} vehicles.";
        });
    }

    private async Task ExecuteAsync(string status, Func<Task> operation)
    {
        SetBusy(true);
        StatusText.Text = status;
        DetailsText.Text = string.Empty;
        try
        {
            await operation();
        }
        catch (RpcException exception)
        {
            StatusText.Text = $"Request failed ({exception.StatusCode})";
            DetailsText.Text = string.IsNullOrWhiteSpace(exception.Status.Detail)
                ? exception.Message
                : exception.Status.Detail;
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void SetBusy(bool isBusy)
    {
        EditorTabs.IsEnabled = !isBusy && _isConnected;
        RefreshAllButton.IsEnabled = !isBusy && _client is not null && _configurationError is null;
    }

    private void ReplaceItems<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var item in items)
            target.Add(item);
    }

    private void RefreshFilters()
    {
        _stopsView.Refresh();
        _driversView.Refresh();
        _vehiclesView.Refresh();
    }

    private static bool Matches(string query, params string[] values)
    {
        if (string.IsNullOrWhiteSpace(query))
            return true;
        return values.Any(value => value.Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    private bool FilterStop(object item)
    {
        var stop = (Stop)item;
        return Matches(StopSearchBox.Text,
            stop.Code, stop.Name, stop.Zone, stop.Group, stop.Type.ToString(),
            stop.District, stop.Concelho, stop.Freguesia, stop.Observations);
    }

    private bool FilterDriver(object item)
    {
        var driver = (Driver)item;
        return Matches(DriverSearchBox.Text, driver.Code, driver.Name, driver.TeamCode);
    }

    private bool FilterVehicle(object item)
    {
        var vehicle = (Vehicle)item;
        return Matches(VehicleSearchBox.Text,
            vehicle.Code, vehicle.Description, vehicle.Year.ToString(CultureInfo.CurrentCulture),
            vehicle.Type.ToString(), vehicle.Matricula, vehicle.ProductiveSeason.ToString(),
            vehicle.SeatedPlaces.ToString(CultureInfo.CurrentCulture),
            vehicle.StandingPlaces.ToString(CultureInfo.CurrentCulture), vehicle.FuelType.ToString(),
            vehicle.EntryDate, vehicle.ExitDate, vehicle.TccDate, vehicle.InsuranceDate,
            vehicle.InspectionDate, vehicle.ExtinguishersDate, vehicle.VersionDate);
    }

    private void StopSearch_TextChanged(object sender, TextChangedEventArgs e) => _stopsView.Refresh();
    private void DriverSearch_TextChanged(object sender, TextChangedEventArgs e) => _driversView.Refresh();
    private void VehicleSearch_TextChanged(object sender, TextChangedEventArgs e) => _vehiclesView.Refresh();

    private void StopsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (StopsGrid.SelectedItem is Stop stop)
            LoadStopForm(stop);
    }

    private void DriversGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DriversGrid.SelectedItem is Driver driver)
            LoadDriverForm(driver);
    }

    private void VehiclesGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (VehiclesGrid.SelectedItem is Vehicle vehicle)
            LoadVehicleForm(vehicle);
    }

    private void NewStop_Click(object sender, RoutedEventArgs e)
    {
        StopsGrid.SelectedItem = null;
        ResetStopForm();
    }

    private void NewDriver_Click(object sender, RoutedEventArgs e)
    {
        DriversGrid.SelectedItem = null;
        ResetDriverForm();
    }

    private void NewVehicle_Click(object sender, RoutedEventArgs e)
    {
        VehiclesGrid.SelectedItem = null;
        ResetVehicleForm();
    }

    private async void SaveStop_Click(object sender, RoutedEventArgs e)
    {
        if (_client is null)
            return;
        if (string.IsNullOrWhiteSpace(StopCodeBox.Text) || string.IsNullOrWhiteSpace(StopNameBox.Text))
        {
            DetailsText.Text = "Stop code and name are required.";
            return;
        }

        var selected = StopsGrid.SelectedItem as Stop;
        var stop = new Stop
        {
            Id = selected?.Id ?? string.Empty,
            Code = StopCodeBox.Text.Trim(),
            Name = StopNameBox.Text.Trim().ToUpperInvariant(),
            Zone = StopZoneBox.Text.Trim(),
            Group = StopGroupBox.Text.Trim(),
            Type = StopTypeBox.SelectedItem is StopType type ? type : StopType.Unspecified,
            District = StopDistrictBox.Text.Trim(),
            Concelho = StopConcelhoBox.Text.Trim(),
            Freguesia = StopFreguesiaBox.Text.Trim(),
            Observations = StopObservationsBox.Text.Trim()
        };

        await ExecuteAsync(selected is null ? "Creating stop..." : "Saving stop...", async () =>
        {
            var saved = selected is null
                ? await _client.CreateStopAsync(stop)
                : await _client.UpdateStopAsync(stop);
            Upsert(_stops, saved, item => item.Id);
            RefreshFilters();
            StopsGrid.SelectedItem = saved;
            StatusText.Text = "Stop saved";
            DetailsText.Text = $"Saved {saved.Code}.";
        });
    }

    private async void DeleteStop_Click(object sender, RoutedEventArgs e)
    {
        if (_client is null || StopsGrid.SelectedItem is not Stop stop)
            return;
        if (MessageBox.Show($"Delete stop {stop.Code}?", "Confirm delete",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        await ExecuteAsync("Deleting stop...", async () =>
        {
            await _client.DeleteStopAsync(stop.Id);
            _stops.Remove(stop);
            ResetStopForm();
            StatusText.Text = "Stop deleted";
            DetailsText.Text = $"Deleted {stop.Code}.";
        });
    }

    private async void SaveDriver_Click(object sender, RoutedEventArgs e)
    {
        if (_client is null)
            return;
        if (string.IsNullOrWhiteSpace(DriverCodeBox.Text) || string.IsNullOrWhiteSpace(DriverNameBox.Text))
        {
            DetailsText.Text = "Driver code and name are required.";
            return;
        }

        var selected = DriversGrid.SelectedItem as Driver;
        var driver = new Driver
        {
            Id = selected?.Id ?? string.Empty,
            Code = DriverCodeBox.Text.Trim(),
            Name = DriverNameBox.Text.Trim(),
            TeamCode = DriverTeamCodeBox.Text.Trim()
        };
        if (selected is not null)
            driver.UnavailabilityEvents.Add(selected.UnavailabilityEvents);

        await ExecuteAsync(selected is null ? "Creating driver..." : "Saving driver...", async () =>
        {
            var saved = selected is null
                ? await _client.CreateDriverAsync(driver)
                : await _client.UpdateDriverAsync(driver);
            Upsert(_drivers, saved, item => item.Id);
            RefreshFilters();
            DriversGrid.SelectedItem = saved;
            StatusText.Text = "Driver saved";
            DetailsText.Text = $"Saved {saved.Code}.";
        });
    }

    private async void DeleteDriver_Click(object sender, RoutedEventArgs e)
    {
        if (_client is null || DriversGrid.SelectedItem is not Driver driver)
            return;
        if (MessageBox.Show($"Delete driver {driver.Code}?", "Confirm delete",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        await ExecuteAsync("Deleting driver...", async () =>
        {
            await _client.DeleteDriverAsync(driver.Id);
            _drivers.Remove(driver);
            ResetDriverForm();
            StatusText.Text = "Driver deleted";
            DetailsText.Text = $"Deleted {driver.Code}.";
        });
    }

    private async void SaveVehicle_Click(object sender, RoutedEventArgs e)
    {
        if (_client is null)
            return;
        if (string.IsNullOrWhiteSpace(VehicleCodeBox.Text) ||
            string.IsNullOrWhiteSpace(VehicleDescriptionBox.Text))
        {
            DetailsText.Text = "Vehicle code and description are required.";
            return;
        }
        if (!TryParseOptionalInt(VehicleYearBox.Text, out var year) ||
            !TryParseOptionalInt(VehicleSeatedBox.Text, out var seatedPlaces) ||
            !TryParseOptionalInt(VehicleStandingBox.Text, out var standingPlaces))
        {
            DetailsText.Text = "Year and capacity fields must contain whole numbers.";
            return;
        }

        var selected = VehiclesGrid.SelectedItem as Vehicle;
        var vehicle = new Vehicle
        {
            Id = selected?.Id ?? string.Empty,
            Code = VehicleCodeBox.Text.Trim(),
            Description = VehicleDescriptionBox.Text.Trim(),
            Year = year,
            Type = VehicleTypeBox.SelectedItem is VehicleType type ? type : VehicleType.Unspecified,
            Matricula = VehicleMatriculaBox.Text.Trim(),
            ProductiveSeason = VehicleSeasonBox.SelectedItem is ProductiveSeason season
                ? season
                : ProductiveSeason.Unspecified,
            SeatedPlaces = seatedPlaces,
            StandingPlaces = standingPlaces,
            FuelType = VehicleFuelBox.SelectedItem is FuelType fuel ? fuel : FuelType.Unspecified,
            EntryDate = VehicleEntryDateBox.Text.Trim(),
            ExitDate = VehicleExitDateBox.Text.Trim(),
            TccDate = VehicleTccDateBox.Text.Trim(),
            InsuranceDate = VehicleInsuranceDateBox.Text.Trim(),
            InspectionDate = VehicleInspectionDateBox.Text.Trim(),
            ExtinguishersDate = VehicleExtinguishersDateBox.Text.Trim(),
            VersionDate = VehicleVersionDateBox.Text.Trim()
        };

        await ExecuteAsync(selected is null ? "Creating vehicle..." : "Saving vehicle...", async () =>
        {
            var saved = selected is null
                ? await _client.CreateVehicleAsync(vehicle)
                : await _client.UpdateVehicleAsync(vehicle);
            Upsert(_vehicles, saved, item => item.Id);
            RefreshFilters();
            VehiclesGrid.SelectedItem = saved;
            StatusText.Text = "Vehicle saved";
            DetailsText.Text = $"Saved {saved.Code}.";
        });
    }

    private async void DeleteVehicle_Click(object sender, RoutedEventArgs e)
    {
        if (_client is null || VehiclesGrid.SelectedItem is not Vehicle vehicle)
            return;
        if (MessageBox.Show($"Delete vehicle {vehicle.Code}?", "Confirm delete",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        await ExecuteAsync("Deleting vehicle...", async () =>
        {
            await _client.DeleteVehicleAsync(vehicle.Id);
            _vehicles.Remove(vehicle);
            ResetVehicleForm();
            StatusText.Text = "Vehicle deleted";
            DetailsText.Text = $"Deleted {vehicle.Code}.";
        });
    }

    private static bool TryParseOptionalInt(string text, out int value)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            value = 0;
            return true;
        }
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.CurrentCulture, out value);
    }

    private static void Upsert<T>(ObservableCollection<T> items, T replacement, Func<T, string> id)
    {
        var index = -1;
        for (var i = 0; i < items.Count; i++)
        {
            if (id(items[i]) == id(replacement))
            {
                index = i;
                break;
            }
        }

        if (index < 0)
            items.Add(replacement);
        else
            items[index] = replacement;
    }

    private void LoadStopForm(Stop stop)
    {
        StopFormTitle.Text = $"Edit stop {stop.Code}";
        SaveStopButton.Content = "Save";
        DeleteStopButton.IsEnabled = true;
        StopCodeBox.Text = stop.Code;
        StopNameBox.Text = stop.Name;
        StopZoneBox.Text = stop.Zone;
        StopGroupBox.Text = stop.Group;
        StopTypeBox.SelectedItem = stop.Type;
        StopDistrictBox.Text = stop.District;
        StopConcelhoBox.Text = stop.Concelho;
        StopFreguesiaBox.Text = stop.Freguesia;
        StopObservationsBox.Text = stop.Observations;
    }

    private void LoadDriverForm(Driver driver)
    {
        DriverFormTitle.Text = $"Edit driver {driver.Code}";
        SaveDriverButton.Content = "Save";
        DeleteDriverButton.IsEnabled = true;
        DriverCodeBox.Text = driver.Code;
        DriverNameBox.Text = driver.Name;
        DriverTeamCodeBox.Text = driver.TeamCode;
    }

    private void LoadVehicleForm(Vehicle vehicle)
    {
        VehicleFormTitle.Text = $"Edit vehicle {vehicle.Code}";
        SaveVehicleButton.Content = "Save";
        DeleteVehicleButton.IsEnabled = true;
        VehicleCodeBox.Text = vehicle.Code;
        VehicleDescriptionBox.Text = vehicle.Description;
        VehicleYearBox.Text = vehicle.Year == 0 ? string.Empty : vehicle.Year.ToString(CultureInfo.CurrentCulture);
        VehicleTypeBox.SelectedItem = vehicle.Type;
        VehicleMatriculaBox.Text = vehicle.Matricula;
        VehicleSeasonBox.SelectedItem = vehicle.ProductiveSeason;
        VehicleSeatedBox.Text = vehicle.SeatedPlaces == 0 ? string.Empty : vehicle.SeatedPlaces.ToString(CultureInfo.CurrentCulture);
        VehicleStandingBox.Text = vehicle.StandingPlaces == 0 ? string.Empty : vehicle.StandingPlaces.ToString(CultureInfo.CurrentCulture);
        VehicleFuelBox.SelectedItem = vehicle.FuelType;
        VehicleEntryDateBox.Text = vehicle.EntryDate;
        VehicleExitDateBox.Text = vehicle.ExitDate;
        VehicleTccDateBox.Text = vehicle.TccDate;
        VehicleInsuranceDateBox.Text = vehicle.InsuranceDate;
        VehicleInspectionDateBox.Text = vehicle.InspectionDate;
        VehicleExtinguishersDateBox.Text = vehicle.ExtinguishersDate;
        VehicleVersionDateBox.Text = vehicle.VersionDate;
    }

    private void ResetStopForm()
    {
        StopFormTitle.Text = "New stop";
        SaveStopButton.Content = "Create";
        DeleteStopButton.IsEnabled = false;
        StopCodeBox.Clear();
        StopNameBox.Clear();
        StopZoneBox.Clear();
        StopGroupBox.Clear();
        StopTypeBox.SelectedIndex = 0;
        StopDistrictBox.Clear();
        StopConcelhoBox.Clear();
        StopFreguesiaBox.Clear();
        StopObservationsBox.Clear();
    }

    private void ResetDriverForm()
    {
        DriverFormTitle.Text = "New driver";
        SaveDriverButton.Content = "Create";
        DeleteDriverButton.IsEnabled = false;
        DriverCodeBox.Clear();
        DriverNameBox.Clear();
        DriverTeamCodeBox.Clear();
    }

    private void ResetVehicleForm()
    {
        VehicleFormTitle.Text = "New vehicle";
        SaveVehicleButton.Content = "Create";
        DeleteVehicleButton.IsEnabled = false;
        VehicleCodeBox.Clear();
        VehicleDescriptionBox.Clear();
        VehicleYearBox.Clear();
        VehicleTypeBox.SelectedIndex = 0;
        VehicleMatriculaBox.Clear();
        VehicleSeasonBox.SelectedIndex = 0;
        VehicleSeatedBox.Clear();
        VehicleStandingBox.Clear();
        VehicleFuelBox.SelectedIndex = 0;
        VehicleEntryDateBox.Clear();
        VehicleExitDateBox.Clear();
        VehicleTccDateBox.Clear();
        VehicleInsuranceDateBox.Clear();
        VehicleInspectionDateBox.Clear();
        VehicleExtinguishersDateBox.Clear();
        VehicleVersionDateBox.Clear();
    }
}
