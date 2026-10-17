using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PowerLedger.Contracts;

namespace PowerLedger.App;

/// <summary>Which kind of smart plug Settings is setting up: one on this network, or a sensor in Home Assistant.</summary>
internal enum PlugPanel
{
    Network = 0,
    HomeAssistant = 1,
}

/// <summary>A plug found on the network, as Settings lists it.</summary>
/// <param name="Line">"PC plug · Shelly Plus Plug S · 192.168.1.40 · 63 W".</param>
/// <param name="CanUse">It has a power meter, so it can stand for the PC.</param>
/// <param name="IsInUse">It is the plug in use.</param>
internal sealed record FoundPlugRow(FoundPlug Plug, string Line, bool CanUse, bool IsInUse, ICommand Use)
{
    /// <summary>Its Use button shows: it can stand for the PC and isn't in use already.</summary>
    public bool ShowsUse => CanUse && !IsInUse;
}

/// <summary>One of Home Assistant's sensors, as Settings lists it; an empty entity is "None", for no energy sensor.</summary>
/// <param name="Line">"PC plug Power · 63.2 W".</param>
/// <param name="IsInUse">It is the sensor read, or for "None", no energy sensor is.</param>
internal sealed record SensorRow(string Entity, string Name, string Line, bool IsInUse, ICommand Use);

/// <summary>
/// Settings' smart plug (Plan AG), the same in every look: find a Shelly or a Kasa plug on this network, or look at one
/// address, and use one; or connect to Home Assistant with a long-lived access token and use one of its power sensors, and an
/// energy sensor if the owner likes; and say whether the plug powers this PC alone or its monitors too. The plug in use is
/// part of the service's settings, so the service form saves it as it saves the rest, whenever the owner changes it.
///
/// A secret goes one way, as the UPS server's password does: a Shelly's password or Home Assistant's token is sent with the
/// next save and then let go of; the service keeps it encrypted and never sends it back, so the form shows only that one is
/// saved. Each panel keeps its own, so a token typed for Home Assistant never goes with a plug on the network. While Settings
/// shows and a plug is in use, the plug is read through the service every few seconds and the reading shown as it comes.
/// Only a service whose status lists the plug source is asked anything; for an older one the section doesn't show.
/// </summary>
internal sealed class PlugForm : ObservableObject
{
    /// <summary>How often the plug in use is read while Settings shows.</summary>
    public static readonly TimeSpan ReadEvery = TimeSpan.FromSeconds(3);

    private readonly IServiceLink _link;
    private readonly UiThreads _threads;
    private readonly CultureInfo _culture;
    private readonly Action _changed;
    private PlugSettings _saved = PlugSettings.Off;
    private PlugSettings? _inUse;
    private bool _supported;
    private PlugPanel _panel;
    private string _address = "";
    private bool _isFinding;
    private string? _findMessage;
    private string? _networkPassword;
    private string _homeAssistantAddress = "";
    private string? _token;
    private bool _isConnecting;
    private string? _connectMessage;
    private (string Entity, string Name)? _powerSensor;
    private string _energyEntity = "";
    private PlugLoad _load;
    private string? _reading;
    private bool _readingFailed;
    private string? _said;
    private ITimer? _timer;
    private int _generation;
    private bool _readOnItsWay;

    /// <summary>The sensors Home Assistant listed, as it listed them; empty until the owner connects, or loaded with the ones
    /// in use.</summary>
    private List<PlugSensor> _sensors = [];

    /// <param name="changed">The owner changed what is saved; the service form saves.</param>
    public PlugForm(IServiceLink link, UiThreads threads, CultureInfo culture, Action changed)
    {
        _link = link;
        _threads = threads;
        _culture = culture;
        _changed = changed;
        Find = new RelayCommand(() => _ = FindAsync(null), () => !IsFinding);
        Look = new RelayCommand(() => _ = FindAsync(Address), () => !IsFinding);
        Connect = new RelayCommand(() => _ = ConnectAsync(), () => !IsConnecting);
        StopUsing = new RelayCommand(() => Choose(null));
        Rows();
    }

    /// <summary>The service reads smart plugs: its status lists the plug source.</summary>
    public bool Supported { get => _supported; private set => SetProperty(ref _supported, value); }

    public PlugPanel Panel
    {
        get => _panel;
        set
        {
            if (SetProperty(ref _panel, value)) OnPropertyChanged(nameof(IsHomeAssistant));
        }
    }

    /// <summary>Home Assistant's panel shows, rather than the network's.</summary>
    public bool IsHomeAssistant => Panel == PlugPanel.HomeAssistant;

    /// <summary>A plug is in use.</summary>
    public bool HasPlug => _inUse is not null;

    /// <summary>"PC plug at 192.168.1.40", "PC plug Power in Home Assistant", or "None".</summary>
    public string InUse => _inUse is not { } plug ? "None"
        : plug.Kind == PlugKind.HomeAssistant ? $"{Named(plug.Name, plug.Entity)} in Home Assistant"
        : string.IsNullOrWhiteSpace(plug.Name) ? plug.Address : $"{plug.Name.Trim()} at {plug.Address}";

    public ICommand StopUsing { get; }

    /// <summary>Look over the network.</summary>
    public ICommand Find { get; }

    /// <summary>Look at <see cref="Address"/> alone.</summary>
    public ICommand Look { get; }

    /// <summary>A plug's name or address typed, to look at it alone.</summary>
    public string Address { get => _address; set => SetProperty(ref _address, value ?? ""); }

    public bool IsFinding
    {
        get => _isFinding;
        private set
        {
            if (!SetProperty(ref _isFinding, value)) return;
            ((RelayCommand)Find).NotifyCanExecuteChanged();
            ((RelayCommand)Look).NotifyCanExecuteChanged();
        }
    }

    /// <summary>"Looking for plugs on this network…", or why none were found.</summary>
    public string? FindMessage { get => _findMessage; private set => SetProperty(ref _findMessage, value); }

    public ObservableCollection<FoundPlugRow> Found { get; } = [];

    /// <summary>A Shelly's password, typed: sent with the next save of a plug on the network and then let go of; empty
    /// forgets the one held. Write only.</summary>
    public string? NetworkPassword
    {
        get => null;
        set
        {
            if (value is null) return;
            _networkPassword = value;
            if (_inUse is { Kind: not PlugKind.HomeAssistant })
            {
                Save();
                ReadNow();
            }
        }
    }

    /// <summary>The service holds a password for the plug on the network in use.</summary>
    public bool NetworkHasPassword => _inUse is { Kind: not PlugKind.HomeAssistant } plug && Holds(plug);

    /// <summary>Home Assistant's address, typed: "http://homeassistant.local:8123".</summary>
    public string HomeAssistantAddress { get => _homeAssistantAddress; set => SetProperty(ref _homeAssistantAddress, value ?? ""); }

    /// <summary>Home Assistant's long-lived access token, pasted: used to connect, and sent with the next save of a Home
    /// Assistant sensor and then let go of; empty forgets the one held. Write only.</summary>
    public string? Token
    {
        get => null;
        set
        {
            if (value is null) return;
            _token = value;
            if (_inUse is { Kind: PlugKind.HomeAssistant })
            {
                Save();
                ReadNow();
            }
        }
    }

    /// <summary>The service holds a token for the Home Assistant in use.</summary>
    public bool HasToken => _inUse is { Kind: PlugKind.HomeAssistant } plug && Holds(plug);

    /// <summary>Connect to Home Assistant and list its sensors.</summary>
    public ICommand Connect { get; }

    public bool IsConnecting
    {
        get => _isConnecting;
        private set
        {
            if (SetProperty(ref _isConnecting, value)) ((RelayCommand)Connect).NotifyCanExecuteChanged();
        }
    }

    /// <summary>"Connecting to Home Assistant…", or what went wrong.</summary>
    public string? ConnectMessage { get => _connectMessage; private set => SetProperty(ref _connectMessage, value); }

    /// <summary>Home Assistant's power sensors, each with its Use button.</summary>
    public ObservableCollection<SensorRow> PowerSensors { get; } = [];

    /// <summary>"None" first, then each energy sensor, each with its Use button.</summary>
    public ObservableCollection<SensorRow> EnergySensors { get; } = [];

    /// <summary>Some sensors are listed, so the lists show.</summary>
    public bool HasSensors => PowerSensors.Count > 0;

    /// <summary>The power sensor in use, or chosen; setting one puts it in use, and saves.</summary>
    public SensorRow? PowerSensor
    {
        get => _powerSensor is { } chosen ? PowerSensors.FirstOrDefault(row => row.Entity == chosen.Entity) : null;
        set
        {
            if (value is null || value.Entity.Length == 0) return;
            _powerSensor = (value.Entity, value.Name);
            Choose(HomeAssistantPlug());
        }
    }

    /// <summary>The energy sensor in use, or "None"; setting one saves, once a power sensor is in use.</summary>
    public SensorRow? EnergySensor
    {
        get => EnergySensors.FirstOrDefault(row => row.Entity == _energyEntity);
        set
        {
            if (value is null) return;
            _energyEntity = value.Entity;
            if (_inUse is { Kind: PlugKind.HomeAssistant } && _powerSensor is not null) Choose(HomeAssistantPlug());
            else Rows();
        }
    }

    /// <summary>What the plug powers: this PC alone, or this PC and its monitors.</summary>
    public PlugLoad Load
    {
        get => _load;
        set
        {
            if (SetProperty(ref _load, value) && _inUse is not null) Save();
        }
    }

    /// <summary>The plug's reading, as last read through the service: "63 W at the wall", or what went wrong.</summary>
    public string? Reading { get => _reading; private set => SetProperty(ref _reading, value); }

    public bool ReadingFailed { get => _readingFailed; private set => SetProperty(ref _readingFailed, value); }

    /// <summary>What the service says of the plug in use while it can't read it; null while it can.</summary>
    public string? Said { get => _said; private set => SetProperty(ref _said, value); }

    /// <summary>Fills the form from the service's settings, as the service form loads them. Nothing is saved.</summary>
    public void Fill(PlugSettings? plug)
    {
        _saved = plug ?? PlugSettings.Off;
        _inUse = _saved.IsSetUp ? _saved with { Secret = null } : null;
        _networkPassword = null;
        _token = null;
        SetProperty(ref _load, _saved.Load, nameof(Load));
        _sensors = [];
        _powerSensor = null;
        _energyEntity = "";
        if (_saved is { IsSetUp: true, Kind: PlugKind.HomeAssistant })
        {
            Panel = PlugPanel.HomeAssistant;
            HomeAssistantAddress = _saved.Address;
            _powerSensor = (_saved.Entity.Trim(), Named(_saved.Name, _saved.Entity));
            _sensors.Add(new PlugSensor(_saved.Entity.Trim(), Named(_saved.Name, _saved.Entity), "", Energy: false));
            if (!string.IsNullOrWhiteSpace(_saved.EnergyEntity))
            {
                _energyEntity = _saved.EnergyEntity.Trim();
                _sensors.Add(new PlugSensor(_energyEntity, _energyEntity, "", Energy: true));
            }
        }
        else if (_saved.IsSetUp)
        {
            Panel = PlugPanel.Network;
        }
        Reading = null;
        ReadingFailed = false;
        InUseChanged();
    }

    /// <summary>The plug settings the form describes, for the service form's save.</summary>
    public PlugSettings Settings()
    {
        if (_inUse is not { } plug) return PlugSettings.Off;
        var home = plug.Kind == PlugKind.HomeAssistant;
        return plug with
        {
            Load = Load,
            Secret = home ? _token : _networkPassword,
            HasSecret = home ? HasToken : NetworkHasPassword,
        };
    }

    /// <summary>The service took <paramref name="sent"/>: it holds the secret sent, or forgot it, and holds none once no plug
    /// is set up. The secret typed is let go of unless the owner has typed another since.</summary>
    public void TakeSaved(PlugSettings? sent)
    {
        var plug = sent ?? PlugSettings.Off;
        var held = plug.IsSetUp && (plug.Secret is { } secret ? secret.Length > 0 : plug.HasSecret);
        _saved = plug with { Secret = null, HasSecret = held };
        if (ReferenceEquals(_networkPassword, plug.Secret)) _networkPassword = null;
        if (ReferenceEquals(_token, plug.Secret)) _token = null;
        OnPropertyChanged(nameof(NetworkHasPassword));
        OnPropertyChanged(nameof(HasToken));
    }

    /// <summary>What the service's status says: whether it reads plugs, and what it says of the plug in use while it can't
    /// read it. Call on the UI thread.</summary>
    public void ShowStatus(ServiceStatus? status)
    {
        var source = status?.Sources.OfType<SourceStatus>().FirstOrDefault(s => s.Name == "plug");
        Supported = source is { Supported: true };
        var note = source?.Unavailable;
        // Right after a plug is chosen the service may not have read it yet, or not yet put it in force: neither is news.
        var passing = note is null || note.EndsWith(" not read yet", StringComparison.Ordinal) || note == "no smart plug is set up";
        Said = HasPlug && !passing && !string.IsNullOrWhiteSpace(note) ? note : null;
    }

    /// <summary>Reads the plug in use now, and every <see cref="ReadEvery"/> until <see cref="Stop"/>. Call on the UI thread.</summary>
    public void Start(TimeProvider clock)
    {
        _timer ??= clock.CreateTimer(_ => _threads.Post(ReadNow), null, ReadEvery, ReadEvery);
        ReadNow();
    }

    public void Stop()
    {
        _timer?.Dispose();
        _timer = null;
    }

    /// <summary>Looks over the network, or at one address, and lists what answered.</summary>
    public async Task FindAsync(string? address)
    {
        if (IsFinding) return;
        IsFinding = true;
        FindMessage = string.IsNullOrWhiteSpace(address) ? "Looking for plugs on this network…" : $"Looking at {address.Trim()}…";
        var found = await _link.FindPlugsAsync(string.IsNullOrWhiteSpace(address) ? null : address.Trim()).ConfigureAwait(false);
        _threads.Post(() =>
        {
            IsFinding = false;
            FindMessage = found.Plugs.Count > 0 ? null : found.Message ?? "No plug PowerLedger can read answered.";
            Found.Clear();
            foreach (var plug in found.Plugs) Found.Add(Row(plug));
        });
    }

    /// <summary>Uses a plug found: it is in use from now on, and saved.</summary>
    public void Use(FoundPlugRow row)
    {
        if (!row.CanUse) return;
        Choose(new PlugSettings { Kind = row.Plug.Kind, Address = row.Plug.Address, Name = row.Plug.Name });
    }

    /// <summary>Connects to Home Assistant with the token typed, or the one held for it, and lists its sensors. Nothing is
    /// saved by listing them: the sensors in use stay in use.</summary>
    public async Task ConnectAsync()
    {
        if (IsConnecting) return;
        IsConnecting = true;
        ConnectMessage = "Connecting to Home Assistant…";
        var asked = new PlugSettings { Kind = PlugKind.HomeAssistant, Address = HomeAssistantAddress.Trim(), Secret = _token };
        var answer = await _link.ReadPlugAsync(asked).ConfigureAwait(false);
        _threads.Post(() =>
        {
            IsConnecting = false;
            if (!answer.Ok)
            {
                ConnectMessage = answer.Message;
                return;
            }
            _sensors = [.. answer.Sensors ?? []];
            Rows();
            ConnectMessage = PowerSensors.Count > 0 ? null : answer.Message is { Length: > 0 } said ? said : "Home Assistant has no power sensors in watts.";
        });
    }

    /// <summary>Puts <paramref name="plug"/> in use, or none, and saves.</summary>
    private void Choose(PlugSettings? plug)
    {
        _inUse = plug;
        if (plug is null)
        {
            _networkPassword = null;
            _token = null;
            _powerSensor = null;
            _energyEntity = "";
        }
        Reading = null;
        ReadingFailed = false;
        Said = null;
        InUseChanged();
        Save();
        ReadNow();
    }

    private PlugSettings HomeAssistantPlug() => new()
    {
        Kind = PlugKind.HomeAssistant,
        Address = HomeAssistantAddress.Trim(),
        Entity = _powerSensor?.Entity ?? "",
        EnergyEntity = _energyEntity,
        Name = _powerSensor?.Name ?? "",
    };

    private void Save() => _changed();

    /// <summary>Whether the secret the service holds belongs to <paramref name="plug"/>: the same kind at the same address.</summary>
    private bool Holds(PlugSettings plug)
        => _saved.HasSecret && _saved.Kind == plug.Kind
           && string.Equals(_saved.Address.Trim(), plug.Address.Trim(), StringComparison.OrdinalIgnoreCase);

    private void InUseChanged()
    {
        _generation++;
        OnPropertyChanged(nameof(HasPlug));
        OnPropertyChanged(nameof(InUse));
        OnPropertyChanged(nameof(NetworkHasPassword));
        OnPropertyChanged(nameof(HasToken));
        for (var i = 0; i < Found.Count; i++) Found[i] = Row(Found[i].Plug);
        Rows();
    }

    /// <summary>Lists Home Assistant's sensors again, each marked whether it is in use.</summary>
    private void Rows()
    {
        var home = _inUse is { Kind: PlugKind.HomeAssistant } plug ? plug : null;
        PowerSensors.Clear();
        foreach (var sensor in _sensors.Where(sensor => !sensor.Energy))
        {
            var row = default(SensorRow);
            row = new SensorRow(sensor.Entity, sensor.Name, Line(sensor), home is not null && home.Entity.Trim() == sensor.Entity,
                new RelayCommand(() => PowerSensor = row!));
            PowerSensors.Add(row);
        }
        EnergySensors.Clear();
        EnergySensors.Add(EnergyRow("", "", "None"));
        foreach (var sensor in _sensors.Where(sensor => sensor.Energy)) EnergySensors.Add(EnergyRow(sensor.Entity, sensor.Name, Line(sensor)));
        OnPropertyChanged(nameof(HasSensors));
        OnPropertyChanged(nameof(PowerSensor));
        OnPropertyChanged(nameof(EnergySensor));
    }

    private SensorRow EnergyRow(string entity, string name, string line)
    {
        var row = default(SensorRow);
        row = new SensorRow(entity, name, line, _energyEntity == entity, new RelayCommand(() => EnergySensor = row!));
        return row;
    }

    /// <summary>Reads the plug in use once through the service, unless a read is on its way; the answer is shown only if the
    /// plug is still the one in use.</summary>
    private void ReadNow()
    {
        if (!Supported || _inUse is null || _readOnItsWay) return;
        _readOnItsWay = true;
        _ = ReadAsync(Settings(), _generation);
    }

    private async Task ReadAsync(PlugSettings asked, int generation)
    {
        PlugOutcome answer;
        try
        {
            answer = await _link.ReadPlugAsync(asked).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            answer = new PlugOutcome(false, error.Message);
        }
        _threads.Post(() =>
        {
            _readOnItsWay = false;
            if (generation != _generation) return;
            Reading = answer.Ok && answer.Watts is { } watts ? Watts(watts, answer.EnergyWh) : answer.Message;
            ReadingFailed = !(answer.Ok && answer.Watts is not null);
        });
    }

    private FoundPlugRow Row(FoundPlug plug)
    {
        var parts = new List<string> { plug.Name };
        if (!string.Equals(plug.Model, plug.Name, StringComparison.Ordinal)) parts.Add(plug.Model);
        parts.Add(plug.Address);
        parts.Add(!plug.Measures ? "no power meter"
            : plug.NeedsPassword ? "asks for a password"
            : plug.Watts is { } watts ? Format.WholeWatts(watts, _culture) + " W"
            : "not read");
        var inUse = _inUse is { } current && current.Kind == plug.Kind && string.Equals(current.Address, plug.Address, StringComparison.OrdinalIgnoreCase);
        var row = default(FoundPlugRow);
        row = new FoundPlugRow(plug, string.Join(" · ", parts), plug.Measures, inUse, new RelayCommand(() => Use(row!)));
        return row;
    }

    private static string Line(PlugSensor sensor)
        => string.IsNullOrWhiteSpace(sensor.State) || sensor.State is "unavailable" or "unknown"
            ? sensor.Name
            : $"{sensor.Name} · {sensor.State} {sensor.Unit}";

    /// <summary>"63 W at the wall · its own counter 12.3 kWh".</summary>
    private string Watts(double watts, double? energyWh)
    {
        var text = Format.WholeWatts(watts, _culture) + " W at the wall";
        if (energyWh is not { } wh || !double.IsFinite(wh)) return text;
        var counter = wh >= 1000 ? (wh / 1000).ToString("0.0", _culture) + " kWh" : Math.Round(wh).ToString("0", _culture) + " Wh";
        return $"{text} · its own counter {counter}";
    }

    private static string Named(string? name, string fallback) => string.IsNullOrWhiteSpace(name) ? fallback.Trim() : name.Trim();
}
