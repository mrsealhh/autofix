using Autofix.Infrastructure;
using Xunit;

namespace Autofix.Tests;

public sealed class RepositoryRootTests
{
    [Fact]
    public void Finds_the_repository_root_from_the_test_output()
    {
        var root = AutofixConfigLoader.FindRepositoryRoot();
        Assert.True(
            File.Exists(Path.Combine(root, "Autofix.slnx")) ||
            File.Exists(Path.Combine(root, "Autofix.sln")) ||
            Directory.Exists(Path.Combine(root, "skills")),
            $"Unexpected root: {root}");
    }
}
