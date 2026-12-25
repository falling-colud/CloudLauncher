using CloudLauncher.Shared;

namespace CloudLauncher.Services;

/// <summary>Thrown when an update could not be proven to be the signed release. Nothing was installed.</summary>
public sealed class UpdateVerificationException(string reason)
    : Exception("The update could not be verified, so it was not installed. Download it from the website instead.")
{
    /// <summary>What did not match, for the log.</summary>
    public string Reason { get; } = reason;
}

/// <summary>What the launcher's windows ask about updates, as the Windows launcher's class of this name answers it. The feed is
/// the Linux launcher's own (see ApiClient) and <see cref="LinuxUpdater"/> does the installing.</summary>
public sealed class UpdateService(ApiClient api)
{
    /// <summary>Where the launcher can always be downloaded by hand.</summary>
    public const string WebsiteUrl = "https://cloudlauncher.co";

    /// <summary>False: the old program stays in place until the new one has shown that it starts.</summary>
    public bool LastUpdateFailed => false;
    public bool LastRepairFailed => false;

    public Task<LauncherReleaseInfo?> GetLatestAsync(CancellationToken ct = default) => api.GetLatestLauncherAsync(ct);

    /// <summary>The latest release if it is newer than the running build and verifies, otherwise null. Swallows network errors
    /// so callers can use it as a best-effort check on launch.</summary>
    public async Task<LauncherReleaseInfo?> CheckForUpdateAsync(CancellationToken ct = default)
    {
        try
        {
            var latest = await api.GetLatestLauncherAsync(ct);
            if (latest is null || !AppVersion.IsNewer(latest.Version)) return null;
            var check = Verify(latest);
            if (check.IsValid) return latest;
            AppLog.Log("update", $"Launcher {latest.Version} is not offered: {check.Failure}.");
        }
        catch { /* best effort */ }
        return null;
    }

    /// <summary>Whether <paramref name="release"/> may be installed: the server is reached over https (or http on this machine),
    /// and the release is signed for a version newer than this one.</summary>
    public UpdateVerification Verify(LauncherReleaseInfo release) =>
        AppSettings.IsSecureServerUrl(api.ServerUrl)
            ? UpdateVerifier.Verify(release)
            : new UpdateVerification(null, $"updates are only installed over https, and the server address is {api.ServerUrl}");

    public Task DownloadAndApplyAsync(LauncherReleaseInfo release, IProgress<double>? progress = null, CancellationToken ct = default) =>
        LinuxUpdater.DownloadAndApplyAsync(release, progress, ct);

    /// <summary>Never asked for: see <see cref="InstallCheck"/>.</summary>
    public Task RepairAsync(IProgress<double>? progress = null, CancellationToken ct = default) =>
        throw new InvalidOperationException("The Linux launcher is one file and has nothing to put back.");
}

/// <summary>Windows looks here for files missing beside its program. The Linux launcher is a single file, so none can be.</summary>
public static class InstallCheck
{
    public static IReadOnlyList<string> Missing => [];
    public static string InstallDir => AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
    public static IReadOnlyList<string> Run() => [];
}
