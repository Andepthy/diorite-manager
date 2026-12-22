using DioriteManager.Application.Templates;
using DioriteManager.Core.Abstractions;
using DioriteManager.Core.Templates;
using DioriteManager.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;

namespace DioriteManager.Infrastructure.Tests;

public sealed class TemplateLibraryTests : IDisposable
{
    private readonly string _tempDirectory =
        Path.Combine(Path.GetTempPath(), $"diorite-template-tests-{Guid.NewGuid():N}");

    private readonly ServiceProvider _provider;

    public TemplateLibraryTests()
    {
        var databasePath = Path.Combine(_tempDirectory, "database", "diorite-manager.db");
        var services = new ServiceCollection();
        services.AddDioriteInfrastructure(options => options.DatabasePath = databasePath);
        _provider = services.BuildServiceProvider();
    }

    public void Dispose()
    {
        _provider.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task TemplateService_CreatesFiltersUpdatesDeletesAndKeepsContentVerbatim()
    {
        await _provider.GetRequiredService<DatabaseInitializer>().InitializeAsync();
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 22, 13, 0, 0, TimeSpan.Zero));
        var service = new TemplateService(_provider.GetRequiredService<ITemplateRepository>(), clock);
        const string content = "  {title}\r\n\r\n{url}\n第一行\n第二行  ";

        var first = await service.CreateTemplateAsync(new TemplateInput(TemplateKind.Text, " 简介 A ", content));
        var prompt = await service.CreateTemplateAsync(
            new TemplateInput(TemplateKind.Prompt, "翻译 A", "保留专有名词。"));

        Assert.True(first.IsSuccess, first.ErrorMessage);
        Assert.Equal("简介 A", first.Value!.Name);
        Assert.Equal(content, first.Value.Content);
        Assert.Equal(clock.Now, first.Value.CreatedAtUtc);
        Assert.True(prompt.IsSuccess, prompt.ErrorMessage);
        var duplicate = await service.CreateTemplateAsync(new TemplateInput(TemplateKind.Text, "简介 a", "other"));
        Assert.False(duplicate.IsSuccess);
        Assert.True(duplicate.FieldErrors.ContainsKey(TemplateService.NameField));

        var filtered = await service.GetTemplatesAsync(TemplateKind.Prompt);
        Assert.Equal("翻译 A", Assert.Single(filtered).Name);
        clock.Now = clock.Now.AddMinutes(5);
        var updated = await service.UpdateTemplateAsync(
            first.Value.Id,
            new TemplateUpdateInput("简介 B", "更新后的 {date}"));
        Assert.True(updated.IsSuccess, updated.ErrorMessage);
        Assert.Equal(TemplateKind.Text, updated.Value!.Kind);
        Assert.Equal(first.Value.CreatedAtUtc, updated.Value.CreatedAtUtc);
        Assert.Equal(clock.Now, updated.Value.UpdatedAtUtc);
        Assert.Equal(2, (await service.GetTemplatesAsync()).Count);

        Assert.True((await service.DeleteTemplateAsync(prompt.Value!.Id)).IsSuccess);
        Assert.Null(await service.GetTemplateAsync(prompt.Value.Id));
        Assert.False((await service.DeleteTemplateAsync(prompt.Value.Id)).IsSuccess);
    }

    [Fact]
    public async Task TemplateService_RejectsEmptyOrOversizedFields()
    {
        await _provider.GetRequiredService<DatabaseInitializer>().InitializeAsync();
        var service = new TemplateService(
            _provider.GetRequiredService<ITemplateRepository>(),
            TimeProvider.System);

        var empty = await service.CreateTemplateAsync(new TemplateInput(TemplateKind.Text, " ", " "));
        var oversized = await service.CreateTemplateAsync(new TemplateInput(
            TemplateKind.Text,
            new string('a', TemplateValidation.MaxNameLength + 1),
            new string('b', TemplateValidation.MaxContentLength + 1)));

        Assert.False(empty.IsSuccess);
        Assert.True(empty.FieldErrors.ContainsKey(TemplateService.NameField));
        Assert.True(empty.FieldErrors.ContainsKey(TemplateService.ContentField));
        Assert.False(oversized.IsSuccess);
        Assert.True(oversized.FieldErrors.ContainsKey(TemplateService.NameField));
        Assert.True(oversized.FieldErrors.ContainsKey(TemplateService.ContentField));
        Assert.Empty(await service.GetTemplatesAsync());
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
