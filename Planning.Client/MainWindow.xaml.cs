using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Grpc.Core;
using Planning.Client.Services;
using Planning.Contracts;

namespace Planning.Client;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<Stop> _stops = [];
    private readonly ObservableCollection<Driver> _drivers = [];
    private readonly ObservableCollection<Vehicle> _vehicles = [];
    private readonly ObservableCollection<DriverUnavailabilityEvent> _driverUnavailability = [];
    private readonly ObservableCollection<PlanningAssignment> _assignments = [];
    private readonly ObservableCollection<WeeklyDriverRow> _weeklyRows = [];
    private readonly ICollectionView _stopsView;
    private readonly ICollectionView _driversView;
    private readonly ICollectionView _vehiclesView;
    private readonly PlanningGrpcClient? _client;
    private readonly string? _configurationError;
    private bool _isConnected;
    private int? _selectedAssignmentId;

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
        DriverUnavailabilityGrid.ItemsSource = _driverUnavailability;
        AssignmentDriverBox.ItemsSource = _drivers;
        AssignmentVehicleBox.ItemsSource = _vehicles;
        WeeklyPlanGrid.ItemsSource = _weeklyRows;
        WeekStartPicker.SelectedDate = StartOfWeek(DateTime.Today);
        FleetServiceDatePicker.SelectedDate = DateTime.Today;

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
            await LoadWeeklyPlanAsync();
            await LoadDailyFleetPlanAsync();
            DetailsText.Text = $"Loaded {_stops.Count} stops, {_drivers.Count} drivers, and {_vehicles.Count} vehicles.";
        });
    }

    private async Task<bool> ExecuteAsync(
        string status,
        Func<Task> operation,
        bool preserveDetails = false)
    {
        var previousStatus = StatusText.Text;
        SetBusy(true);
        StatusText.Text = status;
        if (!preserveDetails)
            DetailsText.Text = string.Empty;
        try
        {
            await operation();
            if (StatusText.Text == status)
                StatusText.Text = previousStatus;
            return true;
        }
        catch (RpcException exception)
        {
            StatusText.Text = $"Request failed ({exception.StatusCode})";
            DetailsText.Text = string.IsNullOrWhiteSpace(exception.Status.Detail)
                ? exception.Message
                : exception.Status.Detail;
            return false;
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

    private static DateTime StartOfWeek(DateTime date)
    {
        var start = date.Date;
        var difference = ((int)start.DayOfWeek - (int)DayOfWeek.Monday + 7) % 7;
        return start.AddDays(-difference);
    }

    private async Task LoadWeeklyPlanAsync(bool preserveDetails = false)
    {
        if (_client is null)
            return;

        await ExecuteAsync("Loading weekly plan...", async () =>
        {
            var selected = WeekStartPicker.SelectedDate ?? StartOfWeek(DateTime.Today);
            var monday = StartOfWeek(selected);
            WeekStartPicker.SelectedDate = monday;
            var plan = await _client.GetWeeklyPlanAsync(monday.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            _assignments.Clear();
            _weeklyRows.Clear();
            WeeklyPlanGrid.Columns.Clear();
            WeeklyPlanGrid.Columns.Add(new DataGridTextColumn
            {
                Header = "Driver",
                Width = new DataGridLength(180),
                Binding = new Binding("DriverLabel")
            });

            for (var day = 0; day < 7; day++)
            {
                var date = monday.AddDays(day);
                var column = new DataGridTextColumn
                {
                    Header = date.ToString("ddd dd", CultureInfo.CurrentCulture),
                    Width = new DataGridLength(1, DataGridLengthUnitType.Star),
                    Binding = new Binding($"Day{day + 1}")
                };
                WeeklyPlanGrid.Columns.Add(column);
            }

            foreach (var weeklyDriver in plan.Drivers)
            {
                var row = new WeeklyDriverRow
                {
                    DriverId = weeklyDriver.Driver.Id,
                    DriverCode = weeklyDriver.Driver.Code,
                    DriverName = weeklyDriver.Driver.Name
                };
                foreach (var assignment in weeklyDriver.Assignments)
                {
                    _assignments.Add(assignment);
                    var parsed = DateTime.TryParseExact(
                        assignment.ServiceDate,
                        "yyyy-MM-dd",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None,
                        out var date);
                    if (!parsed)
                        continue;

                    var vehicle = _vehicles.FirstOrDefault(item => item.Id == assignment.VehicleId);
                    var text = vehicle is null ? "Missing vehicle" : vehicle.Code;
                    var dayIndex = (date.Date - monday).Days;
                    if (dayIndex is >= 0 and < 7)
                        row.SetDay(dayIndex + 1, text);
                }
                _weeklyRows.Add(row);
            }

            WeekRangeText.Text =
                $"{monday:dd MMM yyyy} - {monday.AddDays(6):dd MMM yyyy}";

            var warnings = new System.Collections.Generic.List<string>();
            foreach (var assignment in _assignments)
            {
                var driver = _drivers.FirstOrDefault(item => item.Id == assignment.DriverId);
                var vehicle = _vehicles.FirstOrDefault(item => item.Id == assignment.VehicleId);
                if (vehicle is null)
                    warnings.Add($"Missing vehicle for {assignment.ServiceDate}.");
                if (driver is not null &&
                    driver.UnavailabilityEvents.Any(item =>
                        string.Compare(item.StartDate, assignment.ServiceDate, StringComparison.Ordinal) <= 0 &&
                        string.Compare(item.EndDate, assignment.ServiceDate, StringComparison.Ordinal) >= 0))
                {
                    warnings.Add($"{driver.Code} is unavailable on {assignment.ServiceDate}.");
                }
            }
            WeeklyWarningsText.Text = warnings.Count == 0
                ? "No weekly assignment warnings."
                : string.Join(Environment.NewLine, warnings.Distinct());
        }, preserveDetails);
    }

    private async Task LoadDailyFleetPlanAsync(bool preserveDetails = false)
    {
        if (_client is null || FleetServiceDatePicker.SelectedDate is not DateTime serviceDate)
            return;

        await ExecuteAsync("Loading daily fleet plan...", async () =>
        {
            var selectedDate = serviceDate.Date;
            var plan = await _client.GetDailyFleetPlanAsync(
                selectedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

            FleetDateHeader.Text = selectedDate.ToString(
                "dddd dd-MM-yyyy",
                CultureInfo.CurrentCulture);
            BuildFleetTimeline(plan);
            CapacityConflictsList.ItemsSource = plan.CapacityConflicts
                .Select(conflict => $"{conflict.Description} (assignment {conflict.AssignmentId})")
                .ToList();
            if (plan.CapacityConflicts.Count == 0)
            {
                CapacityConflictsList.ItemsSource = new[]
                {
                    "No capacity conflicts."
                };
            }
        }, preserveDetails);
    }

    private void BuildFleetTimeline(DailyFleetPlan plan)
    {
        FleetTimelineGrid.Children.Clear();
        FleetTimelineGrid.RowDefinitions.Clear();
        FleetTimelineGrid.ColumnDefinitions.Clear();

        FleetTimelineGrid.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = new GridLength(250)
        });
        for (var hour = 0; hour < 24; hour++)
        {
            FleetTimelineGrid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(80)
            });
        }

        FleetTimelineGrid.RowDefinitions.Add(new RowDefinition
        {
            Height = new GridLength(36)
        });
        AddFleetHeaderCell("Driver / vehicle", 0, 0);

        var hourAxis = new Grid();
        for (var hour = 0; hour < 24; hour++)
        {
            hourAxis.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(80)
            });
            var hourLabel = new Border
            {
                BorderBrush = Brushes.LightGray,
                BorderThickness = new Thickness(0, 0, 1, 1),
                Background = Brushes.WhiteSmoke,
                Child = new TextBlock
                {
                    Text = $"{hour:00}:00",
                    Margin = new Thickness(4),
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            Grid.SetColumn(hourLabel, hour);
            hourAxis.Children.Add(hourLabel);
        }
        Grid.SetRow(hourAxis, 0);
        Grid.SetColumn(hourAxis, 1);
        Grid.SetColumnSpan(hourAxis, 24);
        FleetTimelineGrid.Children.Add(hourAxis);

        var assignments = plan.Assignments
            .GroupBy(item => item.Driver.Id)
            .ToDictionary(group => group.Key, group => group.First());
        var rowIndex = 1;
        foreach (var driver in _drivers.OrderBy(item => item.Code, StringComparer.OrdinalIgnoreCase))
        {
            var fleetAssignment = assignments.TryGetValue(driver.Id, out var found)
                ? found
                : null;
            FleetTimelineGrid.RowDefinitions.Add(new RowDefinition
            {
                Height = new GridLength(72)
            });

            var vehicleLabel = fleetAssignment is null
                ? "No assignment"
                : $"{fleetAssignment.Vehicle.Code} - {fleetAssignment.Vehicle.Description}";
            var driverLabel = new StackPanel
            {
                Margin = new Thickness(6),
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock
                    {
                        Text = $"{driver.Code} {driver.Name}".Trim(),
                        FontWeight = FontWeights.SemiBold
                    },
                    new TextBlock
                    {
                        Text = vehicleLabel,
                        Foreground = Brushes.DimGray,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    }
                }
            };
            Grid.SetRow(driverLabel, rowIndex);
            Grid.SetColumn(driverLabel, 0);
            FleetTimelineGrid.Children.Add(driverLabel);

            var track = new Canvas
            {
                Width = 1920,
                Height = 72,
                ClipToBounds = true
            };
            for (var hour = 0; hour < 24; hour++)
            {
                var separator = new Border
                {
                    BorderBrush = Brushes.Gainsboro,
                    BorderThickness = new Thickness(0, 0, 1, 1),
                    Width = 80,
                    Height = 72
                };
                Canvas.SetLeft(separator, hour * 80);
                track.Children.Add(separator);
            }

            if (fleetAssignment is not null)
            {
                var selectedDay = FleetServiceDatePicker.SelectedDate?.Date ?? DateTime.Today;
                DateTime scheduleStart = selectedDay.AddHours(0);
                DateTime scheduleEnd = selectedDay.AddHours(24);
                if (TryParseLocalDateTime(fleetAssignment.Assignment.StartTime, out var parsedStart))
                    scheduleStart = parsedStart;
                if (TryParseLocalDateTime(fleetAssignment.Assignment.EndTime, out var parsedEnd))
                    scheduleEnd = parsedEnd;

                var visibleStart = scheduleStart < selectedDay ? selectedDay : scheduleStart;
                var visibleEnd = scheduleEnd > selectedDay.AddHours(24)
                    ? selectedDay.AddHours(24)
                    : scheduleEnd;
                if (visibleEnd <= visibleStart)
                {
                    visibleStart = selectedDay;
                    visibleEnd = selectedDay.AddHours(24);
                }

                var timelineStart = (visibleStart - selectedDay).TotalMinutes;
                var timelineLength = (visibleEnd - visibleStart).TotalMinutes;
                var left = timelineStart / 1440d * 1920d;
                var width = Math.Max(40d, timelineLength / 1440d * 1920d);
                var conflict = plan.CapacityConflicts.Any(item =>
                    item.AssignmentId == fleetAssignment.Assignment.Id);
                var stopText = fleetAssignment.Assignment.Stops.Count == 0
                    ? "No scheduled stops"
                    : string.Join("  |  ", fleetAssignment.Assignment.Stops
                        .OrderBy(stop => stop.ArrivalTime)
                        .Select(stop =>
                        {
                            var marker = stop.Kind == ScheduleStopKind.Entry
                                ? "IN"
                                : stop.Kind == ScheduleStopKind.Exit
                                    ? "OUT"
                                    : stop.Kind == ScheduleStopKind.EntryExit
                                        ? "IN/OUT"
                                        : "";
                            return $"{marker} {stop.Code} {stop.Name}".Trim();
                        }));
                var block = new Border
                {
                    Width = width - 4,
                    Height = 56,
                    Padding = new Thickness(6, 3, 6, 3),
                    Background = conflict ? Brushes.MistyRose : Brushes.LightSteelBlue,
                    BorderBrush = conflict ? Brushes.Red : Brushes.SteelBlue,
                    BorderThickness = new Thickness(conflict ? 2 : 1),
                    VerticalAlignment = VerticalAlignment.Stretch,
                    Child = new TextBlock
                    {
                        Text = $"{visibleStart:HH:mm}-{visibleEnd:HH:mm}  {fleetAssignment.Vehicle.Code}\n{stopText}",
                        VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    }
                };
                Canvas.SetLeft(block, left + 2);
                Canvas.SetTop(block, 8);
                track.Children.Add(block);

                foreach (var interruption in fleetAssignment.Assignment.Interruptions)
                {
                    if (!TryParseLocalDateTime(interruption.StartTime, out var interruptionStart) ||
                        !TryParseLocalDateTime(interruption.EndTime, out var interruptionEnd))
                        continue;
                    var interruptionVisibleStart = interruptionStart < selectedDay
                        ? selectedDay
                        : interruptionStart;
                    var interruptionVisibleEnd = interruptionEnd > selectedDay.AddHours(24)
                        ? selectedDay.AddHours(24)
                        : interruptionEnd;
                    if (interruptionVisibleEnd <= interruptionVisibleStart)
                        continue;
                    var interruptionLeft =
                        (interruptionVisibleStart - selectedDay).TotalMinutes / 1440d * 1920d;
                    var interruptionWidth = Math.Max(
                        8d,
                        (interruptionVisibleEnd - interruptionVisibleStart).TotalMinutes / 1440d * 1920d);
                    var interruptionBlock = new Border
                    {
                        Width = interruptionWidth,
                        Height = 10,
                        Background = Brushes.OrangeRed,
                        BorderBrush = Brushes.DarkRed,
                        BorderThickness = new Thickness(1),
                        ToolTip = interruption.Reason,
                        Child = new TextBlock
                        {
                            Text = interruption.Reason,
                            FontSize = 9,
                            Foreground = Brushes.White,
                            TextTrimming = TextTrimming.CharacterEllipsis
                        }
                    };
                    Canvas.SetLeft(interruptionBlock, interruptionLeft);
                    Canvas.SetTop(interruptionBlock, 62);
                    track.Children.Add(interruptionBlock);
                }
            }

            Grid.SetRow(track, rowIndex);
            Grid.SetColumn(track, 1);
            Grid.SetColumnSpan(track, 24);
            FleetTimelineGrid.Children.Add(track);
            rowIndex++;
        }

        if (_drivers.Count == 0)
        {
            FleetTimelineGrid.RowDefinitions.Add(new RowDefinition
            {
                Height = new GridLength(48)
            });
            AddFleetHeaderCell("No drivers available.", 1, 0);
        }
    }

    private void AddFleetHeaderCell(string text, int row, int column)
    {
        var cell = new Border
        {
            BorderBrush = Brushes.LightGray,
            BorderThickness = new Thickness(0, 0, 1, 1),
            Background = Brushes.WhiteSmoke,
            Child = new TextBlock
            {
                Text = text,
                Margin = new Thickness(6),
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        Grid.SetRow(cell, row);
        Grid.SetColumn(cell, column);
        FleetTimelineGrid.Children.Add(cell);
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
            Id = selected?.Id ?? 0,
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
            if (selected is null)
            {
                StopsGrid.SelectedItem = null;
                ResetStopForm();
            }
            else
            {
                StopsGrid.SelectedItem = saved;
            }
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
            Id = selected?.Id ?? 0,
            Code = DriverCodeBox.Text.Trim(),
            Name = DriverNameBox.Text.Trim(),
            TeamCode = DriverTeamCodeBox.Text.Trim()
        };
        driver.UnavailabilityEvents.Add(_driverUnavailability);

        await ExecuteAsync(selected is null ? "Creating driver..." : "Saving driver...", async () =>
        {
            var saved = selected is null
                ? await _client.CreateDriverAsync(driver)
                : await _client.UpdateDriverAsync(driver);
            Upsert(_drivers, saved, item => item.Id);
            RefreshFilters();
            if (selected is null)
            {
                DriversGrid.SelectedItem = null;
                ResetDriverForm();
            }
            else
            {
                DriversGrid.SelectedItem = saved;
            }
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
            Id = selected?.Id ?? 0,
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
            if (selected is null)
            {
                VehiclesGrid.SelectedItem = null;
                ResetVehicleForm();
            }
            else
            {
                VehiclesGrid.SelectedItem = saved;
            }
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

    private static void Upsert<T>(ObservableCollection<T> items, T replacement, Func<T, int> id)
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
        _driverUnavailability.Clear();
        foreach (var eventItem in driver.UnavailabilityEvents)
            _driverUnavailability.Add(eventItem);
        RemoveDriverUnavailabilityButton.IsEnabled = false;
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
        _driverUnavailability.Clear();
        DriverUnavailableStartBox.SelectedDate = null;
        DriverUnavailableEndBox.SelectedDate = null;
        DriverUnavailableReasonBox.Clear();
        RemoveDriverUnavailabilityButton.IsEnabled = false;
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

    private void DriverUnavailabilityGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        RemoveDriverUnavailabilityButton.IsEnabled =
            DriverUnavailabilityGrid.SelectedItem is DriverUnavailabilityEvent;
    }

    private void AddDriverUnavailability_Click(object sender, RoutedEventArgs e)
    {
        if (DriverUnavailableStartBox.SelectedDate is null ||
            DriverUnavailableEndBox.SelectedDate is null)
        {
            DetailsText.Text = "Start and end dates are required for unavailability.";
            return;
        }
        var start = DriverUnavailableStartBox.SelectedDate.Value.Date;
        var end = DriverUnavailableEndBox.SelectedDate.Value.Date;
        if (end < start)
        {
            DetailsText.Text = "Unavailability end date cannot be before start date.";
            return;
        }
        _driverUnavailability.Add(new DriverUnavailabilityEvent
        {
            Id = 0,
            StartDate = start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            EndDate = end.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            Description = DriverUnavailableReasonBox.Text.Trim()
        });
        DetailsText.Text = "Unavailability event added. Save the driver to apply it.";
    }

    private void RemoveDriverUnavailability_Click(object sender, RoutedEventArgs e)
    {
        if (DriverUnavailabilityGrid.SelectedItem is DriverUnavailabilityEvent eventItem)
            _driverUnavailability.Remove(eventItem);
    }

    private async void PreviousWeek_Click(object sender, RoutedEventArgs e)
    {
        var selected = WeekStartPicker.SelectedDate ?? StartOfWeek(DateTime.Today);
        WeekStartPicker.SelectedDate = StartOfWeek(selected).AddDays(-7);
        await LoadWeeklyPlanAsync();
    }

    private async void NextWeek_Click(object sender, RoutedEventArgs e)
    {
        var selected = WeekStartPicker.SelectedDate ?? StartOfWeek(DateTime.Today);
        WeekStartPicker.SelectedDate = StartOfWeek(selected).AddDays(7);
        await LoadWeeklyPlanAsync();
    }

    private async void WeekStartPicker_SelectedDateChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (WeekStartPicker.SelectedDate is not null)
            await LoadWeeklyPlanAsync();
    }

    private async void FleetServiceDatePicker_SelectedDateChanged(
        object? sender,
        SelectionChangedEventArgs e)
    {
        if (_isConnected && FleetServiceDatePicker.SelectedDate is not null)
            await LoadDailyFleetPlanAsync();
    }

    private async void RefreshFleetPlan_Click(object sender, RoutedEventArgs e)
    {
        await LoadDailyFleetPlanAsync();
    }

    private async void EditorTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isConnected &&
            ReferenceEquals(e.OriginalSource, EditorTabs) &&
            EditorTabs.SelectedItem is TabItem selectedTab &&
            Equals(selectedTab.Header, "Daily fleet"))
            await LoadDailyFleetPlanAsync();
    }

    private void WeeklyPlanGrid_SelectedCellsChanged(
        object sender,
        SelectedCellsChangedEventArgs e)
    {
        UpdateAssignmentFormFromCurrentCell();
    }

    private void WeeklyPlanGrid_CurrentCellChanged(object? sender, EventArgs e)
    {
        UpdateAssignmentFormFromCurrentCell();
    }

    private void UpdateAssignmentFormFromCurrentCell()
    {
        if (WeeklyPlanGrid.CurrentCell.Item is not WeeklyDriverRow row)
            return;

        UpdateAssignmentFormFromGrid(row, WeeklyPlanGrid.CurrentCell.Column);
    }

    private void UpdateAssignmentFormFromGrid(
        WeeklyDriverRow row,
        DataGridColumn? selectedColumn = null)
    {
        AssignmentDriverBox.SelectedValue = row.DriverId;

        var monday = WeekStartPicker.SelectedDate is DateTime weekStart
            ? StartOfWeek(weekStart)
            : StartOfWeek(DateTime.Today);
        var dayOffset = selectedColumn is not null
            ? selectedColumn.DisplayIndex - 1
            : 0;
        dayOffset = Math.Clamp(dayOffset, 0, 6);
        AssignmentDateBox.SelectedDate = monday.AddDays(dayOffset);

        var date = AssignmentDateBox.SelectedDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var assignment = _assignments.FirstOrDefault(item =>
            item.DriverId == row.DriverId && item.ServiceDate == date);
        if (assignment is not null)
        {
            _selectedAssignmentId = assignment.Id;
            AssignmentVehicleBox.SelectedValue = assignment.VehicleId;
            AssignmentTimeZoneBox.Text = string.IsNullOrWhiteSpace(assignment.Timezone)
                ? "Europe/Lisbon"
                : assignment.Timezone;
            if (TryParseLocalDateTime(assignment.StartTime, out var start) &&
                TryParseLocalDateTime(assignment.EndTime, out var end))
            {
                AssignmentStartTimeBox.Text = start.ToString("HH:mm", CultureInfo.InvariantCulture);
                AssignmentEndTimeBox.Text = end.ToString("HH:mm", CultureInfo.InvariantCulture);
            }
            else
            {
                AssignmentStartTimeBox.Text = "08:00";
                AssignmentEndTimeBox.Text = "18:00";
            }
            SaveAssignmentButton.Content = "Save";
            DeleteAssignmentButton.IsEnabled = true;
        }
        else
        {
            _selectedAssignmentId = null;
            SaveAssignmentButton.Content = "Create";
            DeleteAssignmentButton.IsEnabled = false;
        }
    }

    private void NewAssignment_Click(object sender, RoutedEventArgs e)
    {
        WeeklyPlanGrid.SelectedItem = null;
        ResetAssignmentForm();
    }

    private async void SaveAssignment_Click(object sender, RoutedEventArgs e)
    {
        if (_client is null)
            return;
        if (AssignmentDateBox.SelectedDate is null ||
            AssignmentDriverBox.SelectedValue is not int driverId ||
            AssignmentVehicleBox.SelectedValue is not int vehicleId)
        {
            DetailsText.Text = "Date, driver, and vehicle are required.";
            return;
        }

        var date = AssignmentDateBox.SelectedDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var selectedId = _selectedAssignmentId;
        var startText = AssignmentStartTimeBox.Text.Trim();
        var endText = AssignmentEndTimeBox.Text.Trim();
        var timezone = AssignmentTimeZoneBox.Text.Trim();
        if (!TryParseTime(startText, out var startTime) ||
            !TryParseTime(endText, out var endTime))
        {
            DetailsText.Text = "Start and end times must use HH:mm.";
            return;
        }
        if (startTime == endTime)
        {
            DetailsText.Text = "End time must differ from start time.";
            return;
        }
        if (string.IsNullOrWhiteSpace(timezone))
        {
            DetailsText.Text = "A time zone is required.";
            return;
        }

        var endDate = AssignmentDateBox.SelectedDate.Value.Date;
        if (endTime < startTime)
            endDate = endDate.AddDays(1);

        var assignment = new PlanningAssignment
        {
            Id = selectedId ?? 0,
            DriverId = driverId,
            VehicleId = vehicleId,
            ServiceDate = date,
            Timezone = timezone,
            StartTime = $"{date}T{startTime.ToString(@"hh\:mm", CultureInfo.InvariantCulture)}",
            EndTime = $"{endDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}T{endTime.ToString(@"hh\:mm", CultureInfo.InvariantCulture)}"
        };
        var existing = selectedId is null
            ? null
            : _assignments.FirstOrDefault(item => item.Id == selectedId);
        if (existing is not null)
        {
            foreach (var stop in existing.Stops)
                assignment.Stops.Add(stop);
            foreach (var interruption in existing.Interruptions)
                assignment.Interruptions.Add(interruption);
            foreach (var load in existing.PassengerLoads)
                assignment.PassengerLoads.Add(load);
        }

        var saved = await ExecuteAsync(selectedId is null ? "Creating assignment..." : "Saving assignment...", async () =>
        {
            if (selectedId is null)
                await _client.CreateAssignmentAsync(assignment);
            else
                await _client.UpdateAssignmentAsync(assignment);
            StatusText.Text = "Assignment saved";
            DetailsText.Text = "Assignment saved.";
        });
        await LoadWeeklyPlanAsync(preserveDetails: !saved);
        if (!saved)
            WeeklyWarningsText.Text = $"Assignment rejected: {DetailsText.Text}";
        await LoadDailyFleetPlanAsync(preserveDetails: !saved);
    }

    private async void DeleteAssignment_Click(object sender, RoutedEventArgs e)
    {
        if (_client is null)
            return;
        if (AssignmentDateBox.SelectedDate is null ||
            AssignmentDriverBox.SelectedValue is not int driverId)
            return;
        var date = AssignmentDateBox.SelectedDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var assignment = _selectedAssignmentId is null
            ? null
            : _assignments.FirstOrDefault(item => item.Id == _selectedAssignmentId);
        if (assignment is null)
            return;

        var deleted = await ExecuteAsync("Deleting assignment...", async () =>
        {
            await _client.DeleteAssignmentAsync(assignment.Id);
            StatusText.Text = "Assignment deleted";
            DetailsText.Text = "Assignment deleted.";
        });
        await LoadWeeklyPlanAsync(preserveDetails: !deleted);
        if (!deleted)
            WeeklyWarningsText.Text = $"Assignment rejected: {DetailsText.Text}";
        await LoadDailyFleetPlanAsync(preserveDetails: !deleted);
        ResetAssignmentForm();
    }

    private void ResetAssignmentForm()
    {
        _selectedAssignmentId = null;
        AssignmentDateBox.SelectedDate = WeekStartPicker.SelectedDate ?? StartOfWeek(DateTime.Today);
        AssignmentDriverBox.SelectedIndex = -1;
        AssignmentVehicleBox.SelectedIndex = -1;
        AssignmentStartTimeBox.Text = "08:00";
        AssignmentEndTimeBox.Text = "18:00";
        AssignmentTimeZoneBox.Text = "Europe/Lisbon";
        SaveAssignmentButton.Content = "Create";
        DeleteAssignmentButton.IsEnabled = false;
    }

    private static bool TryParseTime(string value, out TimeSpan result)
    {
        return TimeSpan.TryParseExact(
            value,
            @"hh\:mm",
            CultureInfo.InvariantCulture,
            TimeSpanStyles.None,
            out result);
    }

    private static bool TryParseLocalDateTime(string value, out DateTime result)
    {
        return DateTime.TryParseExact(
            value,
            "yyyy-MM-dd'T'HH:mm",
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeLocal,
            out result);
    }
}

public sealed class WeeklyDriverRow
{
    public int DriverId { get; init; }
    public string DriverCode { get; init; } = string.Empty;
    public string DriverName { get; init; } = string.Empty;
    public string DriverLabel => $"{DriverCode} {DriverName}".Trim();
    public string Day1 { get; private set; } = string.Empty;
    public string Day2 { get; private set; } = string.Empty;
    public string Day3 { get; private set; } = string.Empty;
    public string Day4 { get; private set; } = string.Empty;
    public string Day5 { get; private set; } = string.Empty;
    public string Day6 { get; private set; } = string.Empty;
    public string Day7 { get; private set; } = string.Empty;

    public void SetDay(int day, string value)
    {
        switch (day)
        {
            case 1: Day1 = value; break;
            case 2: Day2 = value; break;
            case 3: Day3 = value; break;
            case 4: Day4 = value; break;
            case 5: Day5 = value; break;
            case 6: Day6 = value; break;
            case 7: Day7 = value; break;
        }
    }
}
