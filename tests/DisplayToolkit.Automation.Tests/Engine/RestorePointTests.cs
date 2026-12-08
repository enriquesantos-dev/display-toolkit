using DisplayToolkit.Automation.Engine;
using DisplayToolkit.Automation.Profiles;
using DisplayToolkit.Automation.Rules;
using DisplayToolkit.Automation.Tests.Fakes;
using DisplayToolkit.Core.Features;

namespace DisplayToolkit.Automation.Tests.Engine;

public sealed class RestorePointTests
{
    private static readonly string Brightness = FeatureCatalog.Brightness.Id;
    private static readonly string PictureMode = FeatureCatalog.PictureMode.Id;
    private static readonly string Contrast = FeatureCatalog.Contrast.Id;
    private static readonly string Sharpness = FeatureCatalog.Sharpness.Id;

    /// <summary>Turned on by a "while Call of Duty is open" rule.</summary>
    private static readonly Profile Game = Profile("Game", (Brightness, 100), (PictureMode, 7), (Sharpness, 60));

    private static readonly Profile Desktop = Profile("Desktop", (Brightness, 70), (PictureMode, 4), (Contrast, 80));

    private static readonly IReadOnlyList<Profile> Profiles = [Game, Desktop];

    /// <summary>The monitor: setting id to current value. Missing ids aren't known (not read yet, or locked).</summary>
    private readonly Dictionary<string, uint> _monitor = new()
    {
        [Brightness] = 70,
        [PictureMode] = 4,
        [Contrast] = 80,
        [Sharpness] = 50,
    };

    private readonly RestorePoint _restore;

    public RestorePointTests() => _restore = new RestorePoint(Read);

    [Fact]
    public void Nothing_comes_back_when_automation_never_took_over()
    {
        Assert.False(_restore.IsActive);
        Assert.Null(_restore.End(Profiles, isSunCycleOn: false));
    }

    [Fact]
    public void The_profile_picked_before_comes_back_with_the_other_values_the_rule_changed()
    {
        TakeOver(new AutomationState(Desktop.Id, AutomationReason.Manual), Game);

        var back = _restore.End(Profiles, isSunCycleOn: true);

        Assert.NotNull(back);
        Assert.Equal(Desktop.Id, back.ProfileId);
        Assert.True(back.IsManualChoice);
        Assert.Equal(Settings((Brightness, 70), (PictureMode, 4), (Contrast, 80), (Sharpness, 50)), back.Settings);
        Assert.False(_restore.IsActive);
    }

    [Fact]
    public void A_profile_whose_values_are_on_the_monitor_comes_back_when_none_was_picked()
    {
        TakeOver(AutomationState.Idle, Game);

        var back = _restore.End(Profiles, isSunCycleOn: false);

        Assert.NotNull(back);
        Assert.Equal(Desktop.Id, back.ProfileId);
        Assert.True(back.IsManualChoice);
    }

    [Fact]
    public void A_recognized_profile_is_not_made_a_manual_choice_while_the_sun_cycle_is_on()
    {
        TakeOver(AutomationState.Idle, Game);

        var back = _restore.End(Profiles, isSunCycleOn: true);

        Assert.Equal(Desktop.Id, back?.ProfileId);
        Assert.False(back?.IsManualChoice);
    }

    [Fact]
    public void Without_a_profile_in_use_the_values_from_before_come_back()
    {
        _monitor[Contrast] = 50; // Desktop no longer matches.
        TakeOver(AutomationState.Idle, Game);

        var back = _restore.End(Profiles, isSunCycleOn: false);

        Assert.NotNull(back);
        Assert.Null(back.ProfileId);
        Assert.False(back.IsManualChoice);
        Assert.Equal(Settings((Brightness, 70), (PictureMode, 4), (Sharpness, 50)), back.Settings);
    }

    [Fact]
    public void A_profile_deleted_meanwhile_leaves_the_values_from_before()
    {
        TakeOver(new AutomationState(Desktop.Id, AutomationReason.Manual), Game);

        var back = _restore.End([Game], isSunCycleOn: false);

        Assert.Null(back?.ProfileId);
        Assert.Equal(Settings((Brightness, 70), (PictureMode, 4), (Sharpness, 50)), back?.Settings);
    }

    [Fact]
    public void No_profile_is_remembered_when_another_rule_was_in_charge()
    {
        TakeOver(new AutomationState(Desktop.Id, AutomationReason.Schedule), Game);

        Assert.Null(_restore.End(Profiles, isSunCycleOn: false)?.ProfileId);
    }

    [Fact]
    public void Only_the_first_take_over_is_remembered()
    {
        TakeOver(new AutomationState(Desktop.Id, AutomationReason.Manual), Game);
        // A second rule takes over from the first: what was in use before the first one still comes back.
        _restore.Begin(new AutomationState(Game.Id, AutomationReason.Condition), Profiles);

        Assert.Equal(Desktop.Id, _restore.End(Profiles, isSunCycleOn: false)?.ProfileId);
    }

    [Fact]
    public void Each_value_is_kept_the_first_time_it_changes()
    {
        TakeOver(AutomationState.Idle, Game);

        _restore.Keep([Brightness]);

        Assert.Equal(70u, _restore.Values[Brightness]);
    }

    [Fact]
    public void Values_that_are_not_known_are_not_kept()
    {
        _monitor.Remove(PictureMode); // Locked in HDR.

        TakeOver(AutomationState.Idle, Game);

        Assert.False(_restore.Values.ContainsKey(PictureMode));
    }

    [Fact]
    public void Keeping_does_nothing_until_automation_takes_over()
    {
        _restore.Keep([Brightness]);

        Assert.False(_restore.IsActive);
        Assert.Empty(_restore.Values);
    }

    [Fact]
    public void What_was_on_the_monitor_wins_over_the_values_stored_in_the_profile()
    {
        _monitor[Brightness] = 50; // Changed by hand after picking Desktop (70).

        TakeOver(new AutomationState(Desktop.Id, AutomationReason.Manual), Game);
        var back = _restore.End(Profiles, isSunCycleOn: false);

        Assert.Equal(Desktop.Id, back?.ProfileId);
        Assert.Equal(50u, back?.Settings[Brightness]);
        Assert.Equal(80u, back?.Settings[Contrast]); // Not changed by the rule: the profile's value.
    }

    [Fact]
    public void A_rule_taking_over_again_before_the_restore_is_written_starts_from_the_same_point()
    {
        TakeOver(new AutomationState(Desktop.Id, AutomationReason.Manual), Game);
        var back = _restore.End(Profiles, isSunCycleOn: false);

        // The game starts again at once: the monitor still shows the game's settings.
        TakeOver(AutomationState.Idle, Game);
        _restore.Written(back!); // The first restore lands late: it no longer counts.
        var again = _restore.End(Profiles, isSunCycleOn: false);

        Assert.Equal(Desktop.Id, again?.ProfileId);
        Assert.Equal(70u, again?.Settings[Brightness]);
        Assert.Equal(4u, again?.Settings[PictureMode]);
    }

    [Fact]
    public void A_rule_taking_over_after_the_restore_is_written_reads_the_monitor_again()
    {
        TakeOver(new AutomationState(Desktop.Id, AutomationReason.Manual), Game);
        var back = _restore.End(Profiles, isSunCycleOn: false);
        Write(back!.Settings);
        _restore.Written(back);

        _monitor[Contrast] = 50; // Desktop no longer matches.
        TakeOver(AutomationState.Idle, Game);

        Assert.Null(_restore.End(Profiles, isSunCycleOn: false)?.ProfileId);
    }

    [Fact]
    public void Discarding_forgets_everything_including_an_unwritten_restore()
    {
        TakeOver(new AutomationState(Desktop.Id, AutomationReason.Manual), Game);
        _ = _restore.End(Profiles, isSunCycleOn: false);

        _restore.Discard();
        Assert.False(_restore.IsActive);

        // Back to Desktop's values except contrast: no profile matches.
        Write(Desktop);
        _monitor[Contrast] = 50;
        TakeOver(AutomationState.Idle, Game);
        Assert.Null(_restore.End(Profiles, isSunCycleOn: false)?.ProfileId);
    }

    /// <summary>
    /// The way the app uses it, with the engine, for the case that left the monitor in the game's settings: the user
    /// picks another profile while the game runs, and the game closes.
    /// </summary>
    [Fact]
    public void Closing_the_game_after_picking_a_profile_during_it_brings_back_the_profile_from_before()
    {
        var time = ManualTimeProvider.AtStockholm(new DateTime(2026, 12, 8, 9, 0, 0));
        var engine = new AutomationEngine(time);
        var cod = new Rule { Id = Guid.NewGuid(), ProfileId = Game.Id, Trigger = new AppTrigger("cod", "Call of Duty") };
        engine.Configure([cod], Profiles.Select(profile => profile.Id), location: null);

        // The user picks Desktop, then the game starts and its rule takes over.
        engine.SetManual(Desktop.Id);
        Write(Desktop);
        var before = engine.State;
        engine.SetActiveConditions([cod.Id]);
        Assert.Equal(AutomationReason.Condition, engine.State.Reason);
        TakeOver(before, Game);

        // While playing, the user picks the game's profile again by hand (and changes a value).
        engine.SetManual(Game.Id);
        _restore.Keep(Game.Settings.Keys);
        _monitor[Brightness] = 90;

        // The game closes.
        engine.SetActiveConditions([]);
        Assert.Equal(AutomationReason.None, engine.State.Reason);
        var back = _restore.End(Profiles, isSunCycleOn: false);

        Assert.NotNull(back);
        Assert.Equal(Desktop.Id, back.ProfileId);
        Assert.Equal(70u, back.Settings[Brightness]);
        Assert.Equal(4u, back.Settings[PictureMode]);
        Assert.Equal(50u, back.Settings[Sharpness]);
    }

    /// <summary>A rule takes over from <paramref name="before"/> and writes <paramref name="profile"/>, as the app does.</summary>
    private void TakeOver(AutomationState before, Profile profile)
    {
        _restore.Begin(before, Profiles);
        _restore.Keep(profile.Settings.Keys);
        Write(profile);
    }

    private void Write(Profile profile) => Write(profile.Settings);

    private void Write(IReadOnlyDictionary<string, uint> settings)
    {
        foreach (var (id, value) in settings)
        {
            _monitor[id] = value;
        }
    }

    private Dictionary<string, uint> Read(IEnumerable<string> ids) =>
        ids.Where(_monitor.ContainsKey).ToDictionary(id => id, id => _monitor[id]);

    private static Dictionary<string, uint> Settings(params (string Id, uint Value)[] settings) =>
        settings.ToDictionary(setting => setting.Id, setting => setting.Value);

    private static Profile Profile(string name, params (string Id, uint Value)[] settings) => new()
    {
        Id = Guid.NewGuid(),
        Name = name,
        Settings = Settings(settings),
    };
}
