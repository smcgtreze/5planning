using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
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
    private bool _isFleetEditInProgress;
    private Point _fleetDragStartPoint;
    private FleetDragState? _activeFleetDrag;
    private int? _selectedAssignmentId;
    private static readonly object FleetDropPreviewTag = new();
    private const double FleetResizeHandleWidth = 8;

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
            .ToDictionary(group => group.Key, group => group.ToList());
        var rowIndex = 1;
        foreach (var driver in _drivers.OrderBy(item => item.Code, StringComparer.OrdinalIgnoreCase))
        {
            var driverAssignments = assignments.TryGetValue(driver.Id, out var found)
                ? found
                : [];
            FleetTimelineGrid.RowDefinitions.Add(new RowDefinition
            {
                Height = new GridLength(72)
            });

            var vehicleLabel = driverAssignments.Count == 0
                ? "No assignment"
                : string.Join(", ", driverAssignments
                    .Select(item => item.Vehicle.Code)
                    .Distinct(StringComparer.OrdinalIgnoreCase));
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
                ClipToBounds = true,
                Background = Brushes.Transparent,
                AllowDrop = true,
                Tag = driver.Id
            };
            track.DragEnter += FleetTrack_DragEnter;
            track.DragOver += FleetTrack_DragOver;
            track.DragLeave += FleetTrack_DragLeave;
            track.Drop += FleetTrack_Drop;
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

            var selectedDay = FleetServiceDatePicker.SelectedDate?.Date ?? DateTime.Today;
            foreach (var fleetAssignment in driverAssignments)
                AddFleetAssignmentBlock(track, fleetAssignment, plan, selectedDay);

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

    private void AddFleetAssignmentBlock(
        Canvas track,
        FleetAssignment fleetAssignment,
        DailyFleetPlan plan,
        DateTime selectedDay)
    {
        var assignment = fleetAssignment.Assignment;
        DateTime scheduleStart = selectedDay;
        DateTime scheduleEnd = selectedDay.AddDays(1);
        var hasStartTime = TryParseLocalDateTime(assignment.StartTime, out var parsedStart);
        var hasEndTime = TryParseLocalDateTime(assignment.EndTime, out var parsedEnd);
        var hasScheduleTimes = hasStartTime && hasEndTime;
        if (hasScheduleTimes)
        {
            scheduleStart = parsedStart;
            scheduleEnd = parsedEnd;
        }

        var visibleStart = scheduleStart < selectedDay ? selectedDay : scheduleStart;
        var visibleEnd = scheduleEnd > selectedDay.AddDays(1)
            ? selectedDay.AddDays(1)
            : scheduleEnd;
        if (visibleEnd <= visibleStart)
        {
            visibleStart = selectedDay;
            visibleEnd = selectedDay.AddDays(1);
        }

        var left = (visibleStart - selectedDay).TotalMinutes / 1440d * track.Width;
        var width = (visibleEnd - visibleStart).TotalMinutes / 1440d * track.Width;
        var conflict = plan.CapacityConflicts.Any(item =>
            item.AssignmentId == assignment.Id);
        var stopText = assignment.Stops.Count == 0
            ? "No scheduled stops"
            : string.Join("  |  ", assignment.Stops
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
            Width = Math.Max(8, width - 4),
            Height = 56,
            Padding = new Thickness(6, 3, 6, 3),
            Background = conflict ? Brushes.MistyRose : Brushes.LightSteelBlue,
            BorderBrush = conflict ? Brushes.Red : Brushes.SteelBlue,
            BorderThickness = new Thickness(conflict ? 2 : 1),
            VerticalAlignment = VerticalAlignment.Stretch,
            ToolTip = hasScheduleTimes
                ? "Drag the middle to move. Drag the start or end edge to resize in 15-minute increments."
                : "This assignment has no schedule times; drag it to another driver to reassign it.",
            Child = new TextBlock
            {
                Text = $"{visibleStart:HH:mm}-{visibleEnd:HH:mm}  {fleetAssignment.Vehicle.Code}\n{stopText}",
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            }
        };
        Canvas.SetLeft(block, left + 2);
        Canvas.SetTop(block, 8);
        block.Tag = new FleetDragState(
            assignment.Clone(),
            left + 2,
            block.Width,
            hasScheduleTimes,
            hasScheduleTimes && scheduleStart >= selectedDay &&
            scheduleStart < selectedDay.AddDays(1),
            hasScheduleTimes && scheduleEnd > selectedDay &&
            scheduleEnd <= selectedDay.AddDays(1),
            FleetDragMode.Move,
            0);
        block.PreviewMouseLeftButtonDown += FleetAssignmentBlock_MouseLeftButtonDown;
        block.MouseMove += FleetAssignmentBlock_MouseMove;
        block.PreviewMouseLeftButtonUp += FleetAssignmentBlock_MouseLeftButtonUp;
        track.Children.Add(block);

        foreach (var interruption in assignment.Interruptions)
        {
            if (!TryParseLocalDateTime(interruption.StartTime, out var interruptionStart) ||
                !TryParseLocalDateTime(interruption.EndTime, out var interruptionEnd))
                continue;
            var interruptionVisibleStart = interruptionStart < selectedDay
                ? selectedDay
                : interruptionStart;
            var interruptionVisibleEnd = interruptionEnd > selectedDay.AddDays(1)
                ? selectedDay.AddDays(1)
                : interruptionEnd;
            if (interruptionVisibleEnd <= interruptionVisibleStart)
                continue;
            var interruptionLeft =
                (interruptionVisibleStart - selectedDay).TotalMinutes / 1440d * track.Width;
            var interruptionWidth = Math.Max(
                8d,
                (interruptionVisibleEnd - interruptionVisibleStart).TotalMinutes / 1440d * track.Width);
            var interruptionBlock = new Border
            {
                Width = interruptionWidth,
                Height = 10,
                Background = Brushes.OrangeRed,
                BorderBrush = Brushes.DarkRed,
                BorderThickness = new Thickness(1),
                ToolTip = interruption.Reason,
                IsHitTestVisible = false,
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

    private void FleetAssignmentBlock_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_isFleetEditInProgress || sender is not Border block ||
            block.Tag is not FleetDragState state ||
            block.Parent is not Canvas track)
            return;

        var blockPoint = e.GetPosition(block);
        var mode = GetFleetDragMode(state, blockPoint.X, block.ActualWidth);
        _fleetDragStartPoint = blockPoint;
        var pointer = e.GetPosition(track);
        _activeFleetDrag = state with
        {
            Mode = mode,
            GrabOffsetX = pointer.X - state.OriginalLeft
        };
        block.CaptureMouse();
    }

    private void FleetAssignmentBlock_MouseMove(object sender, MouseEventArgs e)
    {
        if (sender is not Border block)
            return;

        if (_activeFleetDrag is not FleetDragState state ||
            e.LeftButton != MouseButtonState.Pressed)
        {
            if (block.Tag is FleetDragState hoverState)
            {
                var point = e.GetPosition(block);
                block.Cursor = GetFleetDragMode(hoverState, point.X, block.ActualWidth) switch
                {
                    FleetDragMode.ResizeStart or FleetDragMode.ResizeEnd => Cursors.SizeWE,
                    _ => Cursors.SizeAll
                };
            }
            return;
        }

        var current = e.GetPosition(block);
        if (Math.Abs(current.X - _fleetDragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - _fleetDragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        block.ReleaseMouseCapture();
        block.Opacity = 0.55;
        var data = new DataObject();
        data.SetData(typeof(FleetDragState), state);
        try
        {
            DragDrop.DoDragDrop(block, data, DragDropEffects.Move);
        }
        finally
        {
            block.Opacity = 1;
            _activeFleetDrag = null;
        }
    }

    private static FleetDragMode GetFleetDragMode(
        FleetDragState state,
        double pointerX,
        double blockWidth)
    {
        var nearStart = state.CanResizeStart && pointerX <= FleetResizeHandleWidth;
        var nearEnd = state.CanResizeEnd && pointerX >= blockWidth - FleetResizeHandleWidth;
        if (nearStart && nearEnd)
            return pointerX <= blockWidth / 2
                ? FleetDragMode.ResizeStart
                : FleetDragMode.ResizeEnd;
        if (nearStart)
            return FleetDragMode.ResizeStart;
        if (nearEnd)
            return FleetDragMode.ResizeEnd;
        return FleetDragMode.Move;
    }

    private void FleetAssignmentBlock_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is Border block && block.IsMouseCaptured)
            block.ReleaseMouseCapture();
        _activeFleetDrag = null;
    }

    private void FleetTrack_DragEnter(object sender, DragEventArgs e)
    {
        if (sender is Canvas track && IsFleetDropAllowed(e))
            track.Background = Brushes.Honeydew;
    }

    private void FleetTrack_DragOver(object sender, DragEventArgs e)
    {
        if (sender is not Canvas track ||
            !IsFleetDropAllowed(e) ||
            e.Data.GetData(typeof(FleetDragState)) is not FleetDragState state)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        var pointer = e.GetPosition(track);
        if (pointer.X < 0 || pointer.X > track.Width)
        {
            RemoveFleetDropPreview(track);
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        track.Background = Brushes.Honeydew;
        var preview = GetFleetDropPreview(track, state.BlockWidth);
        if (state.Mode == FleetDragMode.Move)
        {
            var proposedLeft = pointer.X - state.GrabOffsetX;
            var snappedDelta = FleetScheduleEditor.SnapDelta(proposedLeft - state.OriginalLeft);
            Canvas.SetLeft(preview, state.OriginalLeft + snappedDelta / 1440d * track.Width);
        }
        else if (track.Tag is int targetDriverId &&
                 targetDriverId == state.Assignment.DriverId &&
                 FleetServiceDatePicker.SelectedDate is DateTime selectedDate &&
                 TryGetFleetResizeBounds(state, selectedDate.Date, pointer.X, track.Width,
                     out var resizeLeft, out var resizeWidth, out _))
        {
            Canvas.SetLeft(preview, resizeLeft);
            preview.Width = resizeWidth;
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
            return;
        }
        else
        {
            RemoveFleetDropPreview(track);
            track.Background = Brushes.MistyRose;
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
            return;
        }

        e.Effects = DragDropEffects.Move;
        e.Handled = true;
    }

    private void FleetTrack_DragLeave(object sender, DragEventArgs e)
    {
        if (sender is not Canvas track)
            return;

        var pointer = e.GetPosition(track);
        if (pointer.X >= 0 && pointer.X <= track.Width &&
            pointer.Y >= 0 && pointer.Y <= track.Height)
            return;

        track.Background = Brushes.Transparent;
        RemoveFleetDropPreview(track);
    }

    private async void FleetTrack_Drop(object sender, DragEventArgs e)
    {
        if (sender is not Canvas track)
            return;

        track.Background = Brushes.Transparent;
        RemoveFleetDropPreview(track);
        if (_isFleetEditInProgress ||
            track.Tag is not int targetDriverId ||
            e.Data.GetData(typeof(FleetDragState)) is not FleetDragState state ||
            FleetServiceDatePicker.SelectedDate is not DateTime selectedDate)
            return;

        var pointer = e.GetPosition(track);
        if (pointer.X < 0 || pointer.X > track.Width)
        {
            DetailsText.Text = "Drop the assignment within a driver's 24-hour timeline.";
            return;
        }

        var updated = state.Assignment.Clone();
        if (state.Mode == FleetDragMode.Move)
        {
            var proposedLeft = pointer.X - state.GrabOffsetX;
            var deltaMinutes = FleetScheduleEditor.SnapDelta(proposedLeft - state.OriginalLeft);
            if (!state.HasScheduleTimes && deltaMinutes != 0)
            {
                DetailsText.Text = "This assignment has no schedule times and can only be moved to another driver.";
                return;
            }

            if (targetDriverId == state.Assignment.DriverId && deltaMinutes == 0)
                return;

            updated.DriverId = targetDriverId;
            if (deltaMinutes != 0 &&
                !FleetScheduleEditor.TryShiftTimes(updated, deltaMinutes, out var error))
            {
                DetailsText.Text = error;
                return;
            }
            if (deltaMinutes != 0 &&
                TryParseLocalDateTime(updated.StartTime, out var movedStart) &&
                TryParseLocalDateTime(updated.EndTime, out var movedEnd) &&
                (movedEnd <= selectedDate.Date ||
                 movedStart >= selectedDate.Date.AddDays(1)))
            {
                DetailsText.Text =
                    "Keep the moved schedule within the selected day; its end may still cross midnight.";
                return;
            }
        }
        else
        {
            if (targetDriverId != state.Assignment.DriverId)
            {
                DetailsText.Text = "Resize an assignment on its current driver's row.";
                return;
            }

            if (!TryGetFleetResizeDelta(state, selectedDate.Date, pointer.X, track.Width,
                    out var deltaMinutes, out var error))
            {
                DetailsText.Text = error;
                return;
            }
            if (deltaMinutes == 0)
                return;

            var resizeStart = state.Mode == FleetDragMode.ResizeStart;
            if (!TryGetFleetResizeBounds(state, selectedDate.Date, pointer.X, track.Width,
                    out _, out _, out error))
            {
                DetailsText.Text = error;
                return;
            }
            if (!FleetScheduleEditor.TryResize(updated, resizeStart, deltaMinutes, out error))
            {
                DetailsText.Text = error;
                return;
            }
        }
        if (_client is null)
        {
            DetailsText.Text = "The planning server is not connected.";
            return;
        }

        _isFleetEditInProgress = true;
        try
        {
            var saved = await ExecuteAsync("Saving fleet assignment...", async () =>
            {
                await _client.UpdateAssignmentAsync(updated);
                StatusText.Text = "Fleet assignment saved";
                DetailsText.Text = "Fleet assignment saved.";
            });
            await LoadDailyFleetPlanAsync(preserveDetails: true);
            if (!saved)
                StatusText.Text = "Fleet assignment was not changed";
        }
        finally
        {
            _isFleetEditInProgress = false;
        }
    }

    private bool IsFleetDropAllowed(DragEventArgs e) =>
        !_isFleetEditInProgress &&
        e.Data.GetDataPresent(typeof(FleetDragState));

    private static Border GetFleetDropPreview(Canvas track, double width)
    {
        var preview = track.Children
            .OfType<Border>()
            .FirstOrDefault(item => ReferenceEquals(item.Tag, FleetDropPreviewTag));
        if (preview is not null)
            return preview;

        preview = new Border
        {
            Width = width,
            Height = 56,
            Background = Brushes.LightGreen,
            BorderBrush = Brushes.SeaGreen,
            BorderThickness = new Thickness(2),
            Opacity = 0.65,
            IsHitTestVisible = false,
            Tag = FleetDropPreviewTag
        };
        Canvas.SetTop(preview, 8);
        track.Children.Add(preview);
        preview.Width = width;
        return preview;
    }

    private static bool TryGetFleetResizeDelta(
        FleetDragState state,
        DateTime selectedDay,
        double pointerX,
        double trackWidth,
        out int deltaMinutes,
        out string error)
    {
        deltaMinutes = 0;
        if (!state.HasScheduleTimes ||
            !TryParseLocalDateTime(
                state.Mode == FleetDragMode.ResizeStart
                    ? state.Assignment.StartTime
                    : state.Assignment.EndTime,
                out var originalEndpoint))
        {
            error = "The assignment has no valid schedule endpoint to resize.";
            return false;
        }

        var newEndpointMinutes = FleetScheduleEditor.SnapTimelineMinute(pointerX, trackWidth);
        var newEndpoint = selectedDay.AddMinutes(newEndpointMinutes);
        if ((state.Mode == FleetDragMode.ResizeStart &&
             newEndpoint >= selectedDay.AddDays(1)) ||
            (state.Mode == FleetDragMode.ResizeEnd &&
             newEndpoint <= selectedDay))
        {
            error = "The resized endpoint must remain within the selected day's timeline.";
            return false;
        }

        deltaMinutes = (int)(newEndpoint - originalEndpoint).TotalMinutes;
        error = string.Empty;
        return true;
    }

    private static bool TryGetFleetResizeBounds(
        FleetDragState state,
        DateTime selectedDay,
        double pointerX,
        double trackWidth,
        out double left,
        out double width,
        out string error)
    {
        left = state.OriginalLeft;
        width = state.BlockWidth;
        if (!TryGetFleetResizeDelta(state, selectedDay, pointerX, trackWidth,
                out var deltaMinutes, out error))
            return false;

        if (!TryParseLocalDateTime(state.Assignment.StartTime, out var start) ||
            !TryParseLocalDateTime(state.Assignment.EndTime, out var end))
        {
            error = "The assignment has invalid schedule times and cannot be resized.";
            return false;
        }

        if (state.Mode == FleetDragMode.ResizeStart)
            start = start.AddMinutes(deltaMinutes);
        else
            end = end.AddMinutes(deltaMinutes);
        if (end <= start)
        {
            error = "The assignment must have a positive duration.";
            return false;
        }

        var dayStart = selectedDay;
        var dayEnd = selectedDay.AddDays(1);
        var visibleStart = start < dayStart ? dayStart : start;
        var visibleEnd = end > dayEnd ? dayEnd : end;
        if (visibleEnd <= visibleStart)
        {
            error = "The resized assignment must overlap the selected day's timeline.";
            return false;
        }

        left = (visibleStart - dayStart).TotalMinutes / 1440d * trackWidth + 2;
        width = Math.Max(
            1,
            (visibleEnd - visibleStart).TotalMinutes / 1440d * trackWidth - 4);
        error = string.Empty;
        return true;
    }

    private static void RemoveFleetDropPreview(Canvas track)
    {
        foreach (var preview in track.Children
                     .OfType<Border>()
                     .Where(item => ReferenceEquals(item.Tag, FleetDropPreviewTag))
                     .ToList())
            track.Children.Remove(preview);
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

    private sealed record FleetDragState(
        PlanningAssignment Assignment,
        double OriginalLeft,
        double BlockWidth,
        bool HasScheduleTimes,
        bool CanResizeStart,
        bool CanResizeEnd,
        FleetDragMode Mode,
        double GrabOffsetX);

    private enum FleetDragMode
    {
        Move,
        ResizeStart,
        ResizeEnd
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
