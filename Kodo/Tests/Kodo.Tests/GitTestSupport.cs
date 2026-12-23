// Licensed under the GNU GPL-v3.0
using GitSourceControl;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Kodo.Tests;

internal sealed class GitTestRepo : IDisposable
{
    private GitTestRepo()
    {
        Temp = new TempDirectory();
    }

    public TempDirectory Temp { get; }
    public string Root => Temp.Path;
    public GitRepository Repo { get; private set; } = null!;

    public static async Task<GitTestRepo> CreateAsync(string branch = "main")
    {
        var repo = new GitTestRepo();
        await repo.GitOk("init", "-q", "-b", branch);
        await repo.GitOk("config", "user.name", "Test User");
        await repo.GitOk("config", "user.email", "test@example.com");
        await repo.GitOk("config", "core.autocrlf", "false");
        await repo.GitOk("config", "commit.gpgsign", "false");
        await repo.GitOk("config", "tag.gpgsign", "false");
        await repo.GitOk("config", "core.hooksPath", Path.Combine(repo.Root, ".git", "test-hooks"));
        await repo.GitOk("config", "protocol.file.allow", "always");
        repo.Repo = (await GitRepository.DiscoverAsync(repo.Root)) ?? throw new InvalidOperationException("Repository discovery failed.");
        return repo;
    }

    public async Task<GitResult> GitRaw(params string[] args)
        => await GitProcess.RunAsync(Root, args, TimeSpan.FromSeconds(60), CancellationToken.None);

    public async Task<GitResult> GitOk(params string[] args)
    {
        var result = await GitRaw(args);
        Assert.True(result.Success, $"git {string.Join(' ', args)} failed: {result.Error}\n{result.Output}");
        return result;
    }

    public async Task<GitResult> GitOkAt(string directory, params string[] args)
    {
        var result = await GitProcess.RunAsync(directory, args, TimeSpan.FromSeconds(60), CancellationToken.None);
        Assert.True(result.Success, $"git {string.Join(' ', args)} failed: {result.Error}\n{result.Output}");
        return result;
    }

    public string Write(string relativePath, string content)
    {
        var full = Path.Combine([Root, .. relativePath.Split('/')]);
        var directory = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        File.WriteAllText(full, content);
        return full;
    }

    public string Read(string relativePath) => File.ReadAllText(Path.Combine([Root, .. relativePath.Split('/')]));

    public bool Exists(string relativePath) => File.Exists(Path.Combine([Root, .. relativePath.Split('/')]));

    public async Task<string> CommitFileAsync(string relativePath, string content, string message)
    {
        Write(relativePath, content);
        await GitOk("add", "--", relativePath);
        await GitOk("commit", "-m", message);
        return (await GitOk("rev-parse", "HEAD")).Output.Trim();
    }

    public async Task<string> HeadHashAsync() => (await GitOk("rev-parse", "HEAD")).Output.Trim();

    public async Task<string> HeadSubjectAsync() => (await GitOk("log", "-1", "--format=%s")).Output.Trim();

    public void Dispose()
    {
        Temp.Dispose();
    }
}
