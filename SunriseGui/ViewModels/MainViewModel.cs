using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using SunriseGui.Models;
using SunriseGui.Services;
using SunriseProtocol;

namespace SunriseGui.ViewModels;

// Main ViewModel (MVVM): owns UI state and commands, but no direct UI control references.
// The View binds to these properties/commands; changes are pushed via INotifyPropertyChanged.
public partial class MainViewModel : ViewModelBase
{
    private const int DayMinutes = 24 * 60;

    // Framer reassembles incoming transport bytes into complete telemetry lines.
    private readonly TelemetryFramer _telemetryFramer = new TelemetryFramer();
    // ObservableCollections back the chart series; UI updates when points change.
    private readonly ObservableCollection<ObservablePoint> _schedulePoints = new ObservableCollection<ObservablePoint>();
    private readonly ObservableCollection<ObservablePoint> _nowLinePoints = new ObservableCollection<ObservablePoint>();
    // Timer drives the local clock display when not connected to a device.
    private readonly DispatcherTimer _clockTimer;

    // Holds the active transport as the interface type (polymorphism): could be Bluetooth or Simulator.
    private ITransport? _transport;

    // Options shown in the transport ComboBox; bound to ItemsSource in XAML.
    public IReadOnlyList<TransportOption> TransportOptions { get; } =
    [
        new TransportOption(TransportKind.Bluetooth, "Bluetooth"),
        new TransportOption(TransportKind.Simulator, "Simulator"),
    ];

    // [ObservableProperty] (CommunityToolkit.Mvvm source generator) auto-creates
    // a notifying property so bindings update the UI when values change.
    [ObservableProperty] public partial TransportOption SelectedTransport { get; set; } = null!;
    [ObservableProperty] public partial string Endpoint { get; set; } = "";
    [ObservableProperty] public partial bool IsEndpointEditable { get; set; }
    [ObservableProperty] public partial bool CanChangeTransport { get; set; } = true;
    [ObservableProperty] public partial bool IsConnected { get; set; }
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial string ConnectionButtonText { get; set; } = "Connect";
    [ObservableProperty] public partial string ConnectionStatus { get; set; } = "Disconnected";
    [ObservableProperty] public partial string LastError { get; set; } = "";

    [ObservableProperty] public partial string CurrentTimeText { get; set; } = "00:00:00";
    [ObservableProperty] public partial string WakeTimeText { get; set; } = "06:30";
    [ObservableProperty] public partial string LampStateText { get; set; } = "Off";
    [ObservableProperty] public partial string BrightnessText { get; set; } = "0%";

    [ObservableProperty] public partial TimeSpan? WakeTime { get; set; } = new TimeSpan(6, 30, 0);
    [ObservableProperty] public partial decimal FadeInMinutes { get; set; } = 30;
    [ObservableProperty] public partial decimal StayOnMinutes { get; set; } = 720;
    [ObservableProperty] public partial decimal FadeOutMinutes { get; set; } = 30;

    [ObservableProperty] public partial decimal FadeInRed { get; set; } = 255;
    [ObservableProperty] public partial decimal FadeInGreen { get; set; } = 90;
    [ObservableProperty] public partial decimal FadeInBlue { get; set; } = 20;
    [ObservableProperty] public partial decimal PeakRed { get; set; } = 255;
    [ObservableProperty] public partial decimal PeakGreen { get; set; } = 214;
    [ObservableProperty] public partial decimal PeakBlue { get; set; } = 170;
    [ObservableProperty] public partial decimal FadeOutRed { get; set; } = 255;
    [ObservableProperty] public partial decimal FadeOutGreen { get; set; } = 40;
    [ObservableProperty] public partial decimal FadeOutBlue { get; set; } = 0;

    [ObservableProperty] public partial IBrush FadeInColorBrush { get; set; } = Brushes.Black;
    [ObservableProperty] public partial IBrush PeakColorBrush { get; set; } = Brushes.Black;
    [ObservableProperty] public partial IBrush FadeOutColorBrush { get; set; } = Brushes.Black;
    [ObservableProperty] public partial IBrush CurrentColorBrush { get; set; } = Brushes.Black;

    [ObservableProperty] public partial string RawPacketSend { get; set; } = "";
    [ObservableProperty] public partial string RawPacketReceived { get; set; } = "";
    [ObservableProperty] public partial int ReceivedPacketCount { get; set; }
    [ObservableProperty] public partial int InvalidPacketCount { get; set; }

    public ISeries[] ScheduleSeries { get; }
    public Axis[] ScheduleXAxes { get; }
    public Axis[] ScheduleYAxes { get; }

    public MainViewModel()
    {
        SelectedTransport = TransportOptions[0];
        Endpoint = TransportEndpoint.For(SelectedTransport.Kind).Address;

        ScheduleSeries =
        [
            new LineSeries<ObservablePoint>
            {
                Name = "LED brightness",
                Values = _schedulePoints,
                Fill = null,
                GeometrySize = 0,
                LineSmoothness = 0,
            },
            new LineSeries<ObservablePoint>
            {
                Name = "Now",
                Values = _nowLinePoints,
                Fill = null,
                GeometrySize = 0,
                LineSmoothness = 0,
            },
        ];

        ScheduleXAxes =
        [
            new Axis
            {
                Name = "Time",
                MinLimit = 0,
                MaxLimit = 24,
                Labeler = value => FormatHour(value),
            },
        ];

        ScheduleYAxes =
        [
            new Axis
            {
                Name = "Brightness %",
                MinLimit = 0,
                MaxLimit = 100,
                Labeler = value => value.ToString("0", CultureInfo.InvariantCulture) + "%",
            },
        ];

        RebuildScheduleGraph();
        UpdateColorBrushes();
        UpdateNowMarker(DateTime.Now.TimeOfDay);
        UpdateWakeTimeText(BuildSchedule().WakeTime);

        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clockTimer.Tick += (_, _) => OnClockTick();
        _clockTimer.Start();
    }

    // [RelayCommand] generates an ICommand (ApplyCommand) the Button binds to.
    // CanExecute keeps the button disabled when not connected.
    [RelayCommand(CanExecute = nameof(CanApply))]
    private async Task ApplyAsync()
    {
        await SendConfigAsync();
    }

    private bool CanApply()
    {
        return IsConnected;
    }

    // Command for Connect/Disconnect button; guards against double-click with IsBusy.
    [RelayCommand(CanExecute = nameof(CanToggleConnection))]
    private async Task ToggleConnectionAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;

        try
        {
            if (IsConnected)
            {
                await DisconnectTransportAsync(true);
            }
            else
            {
                await ConnectTransportAsync();
            }
        }
        catch (Exception ex)
        {
            // Surface errors to the UI via bound properties instead of crashing.
            LastError = ex.Message;
            ConnectionStatus = "Disconnected";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanToggleConnection()
    {
        return !IsBusy;
    }

    // Creates the selected transport, subscribes to its events, connects, then pushes config.
    private async Task ConnectTransportAsync()
    {
        var option = SelectedTransport;
        var endpoint = option.Kind == TransportKind.Simulator
            ? TransportEndpoint.For(option.Kind)
            : new TransportEndpoint(option.Kind, Endpoint.Trim());

        if (string.IsNullOrWhiteSpace(endpoint.Address))
        {
            LastError = "Endpoint is required.";
            return;
        }

        // Factory returns ITransport: ViewModel doesn't care which concrete type it is.
        var transport = TransportFactory.Create(option.Kind);
        // Subscribe to transport events (event-driven; transport pushes data to us).
        transport.DataReceived += OnTransportDataReceived;
        transport.Faulted += OnTransportFaulted;
        transport.Disconnected += OnTransportDisconnected;

        _transport = transport;
        LastError = "";
        ConnectionStatus = $"Connecting to {option.DisplayName}...";

        try
        {
            await transport.ConnectAsync(endpoint);
            IsConnected = true;
            ConnectionStatus = $"Connected: {option.DisplayName}";
            ResetTelemetry();
            await SendConfigAsync(); // send current schedule immediately after connect
        }
        catch (Exception ex)
        {
            // On failure, clean up the partially-created transport and show the error.
            _transport = null;
            DetachTransport(transport);
            await transport.DisposeAsync();
            IsConnected = false;
            ConnectionStatus = "Disconnected";
            LastError = ex.Message;
        }
    }

    private async Task DisconnectTransportAsync(bool updateStatus)
    {
        var transport = _transport;
        _transport = null;

        if (transport is null)
        {
            IsConnected = false;
            if (updateStatus)
            {
                ConnectionStatus = "Disconnected";
            }

            return;
        }

        DetachTransport(transport);

        try
        {
            await transport.DisconnectAsync();
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }

        await transport.DisposeAsync();
        IsConnected = false;

        if (updateStatus)
        {
            ConnectionStatus = "Disconnected";
        }
    }

    private void DetachTransport(ITransport transport)
    {
        transport.DataReceived -= OnTransportDataReceived;
        transport.Faulted -= OnTransportFaulted;
        transport.Disconnected -= OnTransportDisconnected;
    }

    // Build a config frame from current UI state and send it over the active transport.
    private async Task SendConfigAsync()
    {
        var transport = _transport;
        if (transport is null || !transport.IsConnected)
        {
            LastError = "Connect before applying settings.";
            return;
        }

        try
        {
            var schedule = BuildSchedule();
            var frame = SunriseLampProtocol.BuildConfig(DateTime.Now.TimeOfDay, schedule);
            await transport.WriteAsync(Encoding.ASCII.GetBytes(frame)); // polymorphic write
            RawPacketSend = frame.TrimEnd('\r', '\n'); // show last sent frame in Debug tab
            LastError = "";
            RebuildScheduleGraph();
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
    }

    // Event handler: transport may raise this on a background thread, so marshal to UI thread.
    private void OnTransportDataReceived(byte[] data)
    {
        Dispatcher.UIThread.Post(() => ProcessReceivedData(data));
    }

    // Decode bytes -> lines -> telemetry packets; update bound properties for valid packets.
    private void ProcessReceivedData(byte[] data)
    {
        var text = Encoding.ASCII.GetString(data);

        foreach (var line in _telemetryFramer.Append(text))
        {
            if (SunriseLampProtocol.TryParseTelemetry(line, out var packet, out var error))
            {
                ApplyTelemetry(packet!, line);
            }
            else
            {
                // Count/record bad frames to aid debugging (visible in the Debug tab).
                InvalidPacketCount++;
                LastError = error;
            }
        }
    }

    private void ApplyTelemetry(TelemetryPacket packet, string rawFrame)
    {
        CurrentTimeText = FormatClock(packet.CurrentTime);
        LampStateText = packet.StateText;
        BrightnessText = packet.BrightnessPercent.ToString(CultureInfo.InvariantCulture) + "%";
        CurrentColorBrush = ToBrush(packet.DutyColor);
        UpdateNowMarker(packet.CurrentTime);
        RawPacketReceived = rawFrame;
        ReceivedPacketCount++;
    }

    private void OnTransportFaulted(string message)
    {
        Dispatcher.UIThread.Post(() =>
        {
            LastError = message;
            ConnectionStatus = "Transport fault";
        });
    }

    private void OnTransportDisconnected()
    {
        Dispatcher.UIThread.Post(() => _ = HandleTransportDisconnectedAsync());
    }

    private async Task HandleTransportDisconnectedAsync()
    {
        if (_transport is null)
        {
            return;
        }

        await DisconnectTransportAsync(false);
        ConnectionStatus = "Disconnected: transport lost";
    }

    private void OnClockTick()
    {
        if (IsConnected)
        {
            return;
        }

        var now = DateTime.Now.TimeOfDay;
        CurrentTimeText = FormatClock(now);
        UpdateNowMarker(now);
    }

    private SunriseSchedule BuildSchedule()
    {
        return new SunriseSchedule(
            WakeTime ?? new TimeSpan(6, 30, 0),
            MinutesToSpan(FadeInMinutes),
            MinutesToSpan(StayOnMinutes),
            MinutesToSpan(FadeOutMinutes),
            ToLedColor(FadeInRed, FadeInGreen, FadeInBlue),
            ToLedColor(PeakRed, PeakGreen, PeakBlue),
            ToLedColor(FadeOutRed, FadeOutGreen, FadeOutBlue));
    }

    private static TimeSpan MinutesToSpan(decimal minutes)
    {
        if (minutes <= 0)
        {
            return TimeSpan.Zero;
        }

        return TimeSpan.FromSeconds((double)minutes * 60.0);
    }

    private void RebuildScheduleGraph()
    {
        _schedulePoints.Clear();
        var schedule = BuildSchedule();

        for (var minute = 0; minute <= DayMinutes; minute++)
        {
            var time = TimeSpan.FromMinutes(minute);
            var output = schedule.Evaluate(time);
            _schedulePoints.Add(new ObservablePoint(minute / 60.0, output.Brightness * 100.0));
        }
    }

    private void UpdateNowMarker(TimeSpan now)
    {
        _nowLinePoints.Clear();
        var hours = now.TotalHours;
        _nowLinePoints.Add(new ObservablePoint(hours, 0));
        _nowLinePoints.Add(new ObservablePoint(hours, 100));
    }

    private void UpdateWakeTimeText(TimeSpan wakeTime)
    {
        WakeTimeText = FormatHour(wakeTime.TotalHours);
    }

    private void UpdateColorBrushes()
    {
        FadeInColorBrush = ToBrush(ToLedColor(FadeInRed, FadeInGreen, FadeInBlue));
        PeakColorBrush = ToBrush(ToLedColor(PeakRed, PeakGreen, PeakBlue));
        FadeOutColorBrush = ToBrush(ToLedColor(FadeOutRed, FadeOutGreen, FadeOutBlue));
    }

    private static LedColor ToLedColor(decimal red, decimal green, decimal blue)
    {
        return new LedColor(ToByte(red), ToByte(green), ToByte(blue));
    }

    private static byte ToByte(decimal value)
    {
        if (value <= 0m)
        {
            return 0;
        }

        if (value >= 255m)
        {
            return 255;
        }

        return (byte)decimal.Round(value);
    }

    private static IBrush ToBrush(LedColor color)
    {
        return new SolidColorBrush(Color.FromRgb(color.Red, color.Green, color.Blue));
    }

    private static string FormatClock(TimeSpan value)
    {
        var normalized = SunriseSchedule.NormalizeTimeOfDay(value);
        return normalized.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture);
    }

    private static string FormatHour(double hours)
    {
        var totalMinutes = (int)Math.Round(hours * 60.0);
        totalMinutes = ((totalMinutes % DayMinutes) + DayMinutes) % DayMinutes;
        var hourText = (totalMinutes / 60).ToString("D2", CultureInfo.InvariantCulture);
        var minuteText = (totalMinutes % 60).ToString("D2", CultureInfo.InvariantCulture);
        return hourText + ":" + minuteText;
    }

    private void ResetTelemetry()
    {
        _telemetryFramer.Reset();
        RawPacketReceived = "";
        ReceivedPacketCount = 0;
        InvalidPacketCount = 0;
        LampStateText = "Off";
        BrightnessText = "0%";
        CurrentColorBrush = Brushes.Black;
    }

    // Partial "On...Changed" methods are MVVM Toolkit hooks: they run automatically when a property changes.
    // Used here to keep dependent UI state (endpoint/button text/can-execute) in sync.
    partial void OnSelectedTransportChanged(TransportOption value)
    {
        Endpoint = TransportEndpoint.For(value.Kind).Address;
        UpdateEndpointEditState();
    }

    partial void OnIsConnectedChanged(bool value)
    {
        ConnectionButtonText = value ? "Disconnect" : "Connect";
        CanChangeTransport = !value;
        UpdateEndpointEditState();
        ApplyCommand.NotifyCanExecuteChanged(); // re-evaluate command enabled state
    }

    partial void OnIsBusyChanged(bool value)
    {
        ToggleConnectionCommand.NotifyCanExecuteChanged();
    }

    partial void OnWakeTimeChanged(TimeSpan? value)
    {
        RebuildScheduleGraph();
        UpdateWakeTimeText(BuildSchedule().WakeTime);
    }

    partial void OnFadeInMinutesChanged(decimal value)
    {
        RebuildScheduleGraph();
    }

    partial void OnStayOnMinutesChanged(decimal value)
    {
        RebuildScheduleGraph();
    }

    partial void OnFadeOutMinutesChanged(decimal value)
    {
        RebuildScheduleGraph();
    }

    partial void OnFadeInRedChanged(decimal value) => OnColorChanged();

    partial void OnFadeInGreenChanged(decimal value) => OnColorChanged();

    partial void OnFadeInBlueChanged(decimal value) => OnColorChanged();

    partial void OnPeakRedChanged(decimal value) => OnColorChanged();

    partial void OnPeakGreenChanged(decimal value) => OnColorChanged();

    partial void OnPeakBlueChanged(decimal value) => OnColorChanged();

    partial void OnFadeOutRedChanged(decimal value) => OnColorChanged();

    partial void OnFadeOutGreenChanged(decimal value) => OnColorChanged();

    partial void OnFadeOutBlueChanged(decimal value) => OnColorChanged();

    private void OnColorChanged()
    {
        UpdateColorBrushes();
        RebuildScheduleGraph();
    }

    private void UpdateEndpointEditState()
    {
        IsEndpointEditable = !IsConnected && SelectedTransport.Kind != TransportKind.Simulator;
    }
}
