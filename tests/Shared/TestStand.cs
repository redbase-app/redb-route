namespace redb.Route.Tests.Shared;

/// <summary>
/// The test stand of <c>docker-compose.tests.yml</c>: its keys and shared folders are written by
/// <c>tests/docker/gen-certs.sh</c> into <c>tests/docker/.generated</c> (git-ignored). Found by walking up from the
/// test's bin folder, so it works in this repository and in the published redb-route tree alike.
/// </summary>
internal static class TestStand
{
    /// <summary>
    /// <c>tests/docker/.generated/&lt;subfolder&gt;</c>, or, when no stand folder is found above the bin folder, that
    /// relative path itself (the test then reports the missing files, which names what to run).
    /// </summary>
    public static string Generated(string subfolder)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var docker = Path.Combine(dir.FullName, "tests", "docker");
            if (File.Exists(Path.Combine(docker, "gen-certs.sh")))
                return Path.Combine(docker, ".generated", subfolder);
        }
        return Path.Combine("tests", "docker", ".generated", subfolder);
    }

    /// <summary>The command that starts a profile of the stand, for skip and failure texts.</summary>
    public static string Up(string profile)
        => $"docker compose -f redb.Route/docker-compose.tests.yml --profile {profile} up -d --wait";
}
