using System.IO;
using Fosheptic.Scanner.Storage;
using Fosheptic.Scanner.SystemTools;

namespace Fosheptic.Tests;

public class CacheExclusionTests
{
    [Fact]
    public void Excluded_programs_and_folders_are_recognised_by_name_and_by_path()
    {
        const string discord = @"C:\Users\x\AppData\Roaming\discord\Cache";
        Assert.True(CacheExclusionPolicy.IsExcluded("chromium", "Discord", discord, ["Discord"]));
        Assert.True(CacheExclusionPolicy.IsExcluded("chromium", "Anything", discord, [@"C:\Users\x\AppData\Roaming\discord"]));
        Assert.False(CacheExclusionPolicy.IsExcluded("chromium", "Spotify", @"C:\Users\x\Spotify\Cache", ["Discord"]));
        Assert.False(CacheExclusionPolicy.IsExcluded("chromium", "Discord", discord, []));

        var normalized = CacheExclusionPolicy.NormalizeExclusions(["  Discord ", "discord", "", "C:\\Games\\ModCache"]);
        Assert.Equal(["Discord", "C:\\Games\\ModCache"], normalized);
    }

    [Fact]
    public void AppSettings_persists_game_cache_protection_and_excluded_entries()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "FoshepticSettingsCache-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var settings = new AppSettings(Path.Combine(tempRoot, "settings.json"));
            var initial = settings.Load();
            Assert.True(initial.ProtectGameShaderCaches);
            Assert.Empty(initial.ExcludedCacheEntries);

            settings.Update(s => s with
            {
                ProtectGameShaderCaches = false,
                ExcludedCacheEntries = ["  Steam ", "steam", "Discord"]
            });

            var reloaded = settings.Load();
            Assert.False(reloaded.ProtectGameShaderCaches);
            Assert.Equal(["Steam", "Discord"], reloaded.ExcludedCacheEntries);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }
}
