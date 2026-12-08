using DisplayToolkit.Core.Features;
using DisplayToolkit.Core.Monitors;

namespace DisplayToolkit.Automation.Profiles;

/// <summary>The outcome of applying a profile. <see cref="Failed"/> lists the settings that didn't take effect.</summary>
public sealed record ProfileApplyResult(Profile Profile, IReadOnlyList<ProfileSetting> Failed)
{
    public bool Succeeded => Failed.Count == 0;

    /// <summary>
    /// The settings skipped because HDR was on when they were due (picture mode, brightness...), with their values: to
    /// write once the monitor is back in SDR. Empty when nothing was skipped.
    /// </summary>
    public IReadOnlyDictionary<string, uint> HeldBackInHdr { get; init; } = new Dictionary<string, uint>();
}

/// <summary>Writes a profile's settings to a monitor in <see cref="ApplyStage"/> order.</summary>
public static class ProfileApplier
{
    public static async Task<ProfileApplyResult> ApplyAsync(Profile profile, IProfileTarget target)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(target);

        var failed = new List<ProfileSetting>();
        var heldBack = new Dictionary<string, uint>();
        var stages = ProfileSettings.All
            .Where(setting => profile.Settings.ContainsKey(setting.Id))
            .GroupBy(setting => setting.Stage)
            .OrderBy(stage => stage.Key);

        foreach (var stage in stages)
        {
            if (stage.Key == ApplyStage.WindowsHdr)
            {
                var enabled = profile.Settings[ProfileSettings.WindowsHdrId] != 0;
                if (enabled != target.IsHdrActive && !await target.SetWindowsHdrAsync(enabled))
                {
                    failed.Add(ProfileSettings.WindowsHdr);
                }
                continue;
            }

            // HDR is known here, after the Windows HDR stage: the profile may just have turned it on or off.
            foreach (var setting in stage.Where(setting => IsLockedInHdr(setting, target)))
            {
                heldBack[setting.Id] = profile.Settings[setting.Id];
            }

            // Settings within a stage don't depend on each other: queue them together, then wait for all of them.
            var writes = stage
                .Where(setting => IsApplicable(setting, target))
                .Select(async setting => (Setting: setting, Result: await target.WriteAsync(setting.Feature!, profile.Settings[setting.Id])));
            foreach (var (setting, result) in await Task.WhenAll(writes))
            {
                if (result.Status is not (FeatureStatus.Confirmed or FeatureStatus.AwaitingConfirmation))
                {
                    failed.Add(setting);
                }
            }
        }
        return new ProfileApplyResult(profile, failed) { HeldBackInHdr = heldBack };
    }

    /// <summary>A setting this monitor has but locks while HDR is on, and HDR is on.</summary>
    private static bool IsLockedInHdr(ProfileSetting setting, IProfileTarget target) =>
        target.IsHdrActive
        && setting.Feature is { IsReadOnly: false, AvailableInHdr: false } feature
        && target.Supports(feature);

    /// <summary>
    /// Settings this monitor doesn't have, or that don't apply to the current signal (picture settings in HDR, the HDR
    /// mode in SDR), are skipped rather than reported as failures.
    /// </summary>
    private static bool IsApplicable(ProfileSetting setting, IProfileTarget target) =>
        setting.Feature is { IsReadOnly: false } feature
        && target.Supports(feature)
        && (target.IsHdrActive ? feature.AvailableInHdr : feature != FeatureCatalog.HdrMode);
}
