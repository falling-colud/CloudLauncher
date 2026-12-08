using System.Text.RegularExpressions;
using CloudLauncher.Services;
using CloudLauncher.Shared;

namespace CloudLauncher.Views;

/// <summary>
/// "Create Hosted Mod From Jar" on a mod row (the Windows ModListView's CreateHostedModAsync): publishes a
/// jar no store recognises as a hosted mod on the launcher's own server, uploads it as the first version,
/// then opens the new mod's page.
/// </summary>
internal static class HostFromList
{
    public static async Task CreateModAsync(PackMod mod, PackDetail pack, Action<string, bool> say, Func<Task> rescan)
    {
        if (!mod.IsExternal) { say("This jar is already linked to a known mod.", false); return; }
        if (!File.Exists(mod.FilePath)) { say("Jar file no longer exists.", true); return; }

        var nameAnswer = await InstanceTabsUi.PromptAsync("Create Hosted Mod", "Mod name", CleanModName(Path.GetFileNameWithoutExtension(mod.FileName)), "Next");
        if (nameAnswer is null) return;
        var modName = nameAnswer.Trim();
        if (modName.Length == 0) { say("Mod name cannot be empty.", true); return; }

        var versionAnswer = await InstanceTabsUi.PromptAsync("Upload First Version", "Version string", GuessVersion(mod.FileName), "Create");
        if (versionAnswer is null) return;
        var version = versionAnswer.Trim();
        if (version.Length == 0) { say("Version string cannot be empty.", true); return; }

        say($"Creating hosted mod for {mod.FileName}...", false);
        try
        {
            var loaders = pack.Loader == LoaderKind.None ? null : pack.Loader.ToString().ToLowerInvariant();
            var created = await App.State.Api.CreateModAsync(new CreateModRequest(
                modName, $"Created from {mod.FileName}", null, PackVisibility.Private, pack.MinecraftVersion, loaders));

            say("Uploading first version...", false);
            await App.State.Api.UploadModVersionAsync(created.Id, mod.FilePath, new CreateModVersionRequest(
                version, null, "release", Path.GetFileName(mod.FilePath), pack.MinecraftVersion, loaders));

            say($"Created hosted mod '{created.Name}'.", false);
            await rescan();
            MainWindow.Current.Navigate(new ModDetailPage(created.Id));
        }
        catch (ApiException ex) when (ex.Status == System.Net.HttpStatusCode.NotFound)
        {
            say("Hosted mod support is not deployed on the server yet.", true);
        }
        catch (Exception ex)
        {
            AppLog.LogError(nameof(HostFromList), ex);
            say("Create hosted mod failed: " + ex.Message, true);
        }
    }

    private static string CleanModName(string? fileStem)
    {
        var stem = string.IsNullOrWhiteSpace(fileStem) ? "New mod" : fileStem.Trim();
        stem = Regex.Replace(stem, @"[-_]+", " ");
        stem = Regex.Replace(stem, @"\s+", " ").Trim();
        return string.IsNullOrWhiteSpace(stem) ? "New mod" : stem;
    }

    private static string GuessVersion(string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var match = Regex.Match(stem, @"(?<!\d)(\d+\.\d+(?:\.\d+)?(?:[-+][A-Za-z0-9_.-]+)?)(?!\d)");
        return match.Success ? match.Groups[1].Value : "1.0.0";
    }
}
