using System.Windows.Threading;
using DisplayToolkit.App.ViewModels;
using DisplayToolkit.Core.Monitors;

namespace DisplayToolkit.App.Services;

/// <summary>
/// The monitors the app controls, shared by quick settings, the main window, automation and shortcuts so they all work
/// on the same live state. Keeps a <see cref="MonitorViewModel"/> for every connected monitor (automation runs on all
/// of them at once); <see cref="Current"/> is the one the UI shows. With several monitors the user picks it; the choice
/// is remembered. Lives on the UI thread.
/// </summary>
internal sealed class MonitorContext : IDisposable
{
    /// <summary>EDID manufacturer code of ASUS: preferred when nothing was picked yet.</summary>
    private const string AsusManufacturer = "AUS";

    private readonly MonitorService _monitors;
    private readonly AppSettings _settings;
    private readonly Dispatcher _dispatcher;
    private readonly Dictionary<MonitorSession, MonitorViewModel> _viewModels = [];

    public MonitorContext(MonitorService monitors, AppSettings settings, Dispatcher dispatcher)
    {
        _monitors = monitors;
        _settings = settings;
        _dispatcher = dispatcher;
        monitors.Changed += (_, _) => Update();
        Update();
    }

    /// <summary>Raised when <see cref="Current"/> is replaced, or the monitors or discovery state change.</summary>
    public event EventHandler? Changed;

    /// <summary>The monitor the UI shows and controls, or null while none is available.</summary>
    public MonitorViewModel? Current { get; private set; }

    /// <summary>Every monitor that answered, in the order Windows lists them.</summary>
    public IReadOnlyList<MonitorSession> Monitors => _monitors.Sessions;

    /// <summary>A view model for every connected monitor, in the order Windows lists them.</summary>
    public IReadOnlyList<MonitorViewModel> All => [.. Monitors.Select(session => _viewModels[session])];

    public MonitorDiscoveryState State => _monitors.State;

    public Task RescanAsync() => _monitors.RescanAsync();

    /// <summary>The monitor's name, numbered when several of the same model are connected ("PG32UCWM (2)").</summary>
    public string NameOf(MonitorSession monitor)
    {
        var sameName = Monitors.Where(other => other.Name == monitor.Name).ToList();
        return sameName.Count > 1 ? $"{monitor.Name} ({sameName.IndexOf(monitor) + 1})" : monitor.Name;
    }

    /// <summary>Controls <paramref name="monitor"/> from now on, here and after a restart.</summary>
    public void Select(MonitorSession monitor)
    {
        _settings.Update(current => current with { SelectedMonitor = monitor.Id.Instance });
        Update();
    }

    public void Dispose()
    {
        foreach (var viewModel in _viewModels.Values)
        {
            viewModel.Dispose();
        }
        _viewModels.Clear();
    }

    /// <summary>
    /// Keeps a view model per connected monitor, then picks <see cref="Current"/>: the picked monitor if it's
    /// connected; otherwise the first ASUS monitor, otherwise the first one.
    /// </summary>
    private void Update()
    {
        var sessions = _monitors.Sessions;
        foreach (var gone in _viewModels.Keys.Where(session => !sessions.Contains(session)).ToList())
        {
            _viewModels[gone].Dispose();
            _viewModels.Remove(gone);
        }
        foreach (var session in sessions)
        {
            if (!_viewModels.ContainsKey(session))
            {
                _viewModels[session] = new MonitorViewModel(session, _dispatcher);
            }
        }

        var current = sessions.FirstOrDefault(session => session.Id.Instance == _settings.Current.SelectedMonitor)
            ?? sessions.FirstOrDefault(session => session.Id.Model.StartsWith(AsusManufacturer, StringComparison.OrdinalIgnoreCase))
            ?? (sessions.Count > 0 ? sessions[0] : null);
        Current = current is null ? null : _viewModels[current];
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
