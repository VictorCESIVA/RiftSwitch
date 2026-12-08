using RiftSwitch.ViewModels;

namespace RiftSwitch.Services;

public interface ITrayIconService : IDisposable
{
    event EventHandler? OpenRequested;
    event EventHandler? QuickSwitchRequested;
    event EventHandler? RefreshRequested;
    event EventHandler? QuitRequested;
    event EventHandler<Guid>? SwitchAccountRequested;

    void UpdateAccounts(IReadOnlyList<AccountItemViewModel> accounts);
    void ShowMinimizedBalloon();
}

/// <summary>
/// Headless no-op tray service used in unit and off-screen visual tests so OS taskbar icons are never spawned.
/// </summary>
public sealed class NullTrayIconService : ITrayIconService
{
    public static readonly NullTrayIconService Instance = new();

    public event EventHandler? OpenRequested
    {
        add { }
        remove { }
    }

    public event EventHandler? QuickSwitchRequested
    {
        add { }
        remove { }
    }

    public event EventHandler? RefreshRequested
    {
        add { }
        remove { }
    }

    public event EventHandler? QuitRequested
    {
        add { }
        remove { }
    }

    public event EventHandler<Guid>? SwitchAccountRequested
    {
        add { }
        remove { }
    }

    public void UpdateAccounts(IReadOnlyList<AccountItemViewModel> accounts)
    {
    }

    public void ShowMinimizedBalloon()
    {
    }

    public void Dispose()
    {
    }
}
