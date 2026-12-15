using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ReactorData.EFCore;
using ReactorData.Tests.Models;

namespace ReactorData.Tests;

/// <summary>
/// An entity that is added and then updated several times before a save (a form that updates
/// the new record on every key tap) is written once, without a "Key already added" warning
/// for each update.
/// </summary>
class RepeatedUpdateTests
{
    ServiceProvider _services;
    IModelContext _container;
    SqliteConnection _connection;
    CapturingLoggerProvider _logs;

    [SetUp]
    public void Setup()
    {
        var serviceCollection = new ServiceCollection();
        _logs = new CapturingLoggerProvider();
        serviceCollection.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(_logs));
        _connection = new SqliteConnection("Filename=:memory:");
        _connection.Open();
        serviceCollection.AddReactorData<TestDbContext>(options => options.UseSqlite(_connection));

        _services = serviceCollection.BuildServiceProvider();

        _container = _services.GetRequiredService<IModelContext>();
    }

    [TearDown]
    public void TearDown()
    {
        _connection.Dispose();
        _services.Dispose();
        _logs.Dispose();
    }

    [Test]
    public async Task UpdatingAnAddedEntityBeforeSavingWritesItOnceWithoutWarnings()
    {
        var blog = new Blog { Title = "B" };

        _container.Add(blog);

        foreach (var title in new[] { "Bl", "Blo", "Blog" })
        {
            blog.Title = title;
            _container.Update(blog);
        }

        await _container.Flush();

        _container.GetEntityStatus(blog).Should().Be(EntityStatus.Added);

        _container.Save();

        await _container.Flush();

        _container.GetEntityStatus(blog).Should().Be(EntityStatus.Attached);
        _logs.Warnings.Should().BeEmpty();

        using var dbContext = _services.GetRequiredService<TestDbContext>();
        var saved = await dbContext.Blogs.SingleAsync();
        saved.Title.Should().Be("Blog");
    }

    [Test]
    public async Task UpdatingAnAttachedEntitySeveralTimesBeforeSavingWritesTheLastValuesWithoutWarnings()
    {
        var blog = new Blog { Title = "First" };

        _container.Add(blog);
        _container.Save();
        await _container.Flush();

        foreach (var title in new[] { "Second", "Third" })
        {
            blog.Title = title;
            _container.Update(blog);
        }

        _container.Save();
        await _container.Flush();

        _container.GetEntityStatus(blog).Should().Be(EntityStatus.Attached);
        _logs.Warnings.Should().BeEmpty();

        using var dbContext = _services.GetRequiredService<TestDbContext>();
        var saved = await dbContext.Blogs.SingleAsync();
        saved.Title.Should().Be("Third");
    }

    [Test]
    public async Task ReplacingAnAddedEntityWithANewInstanceSavesTheNewInstance()
    {
        var blog = new Blog { Title = "Draft" };

        _container.Add(blog);
        await _container.Flush();

        var replacement = new Blog { Id = blog.Id, Title = "Final" };
        _container.Replace(blog, replacement);

        _container.Save();
        await _container.Flush();

        _container.GetEntityStatus(replacement).Should().Be(EntityStatus.Attached);
        _logs.Warnings.Should().BeEmpty();

        using var dbContext = _services.GetRequiredService<TestDbContext>();
        var saved = await dbContext.Blogs.SingleAsync();
        saved.Title.Should().Be("Final");
    }

    sealed class CapturingLoggerProvider : ILoggerProvider
    {
        readonly List<string> _warnings = [];

        public IReadOnlyList<string> Warnings
        {
            get
            {
                lock (_warnings)
                {
                    return [.. _warnings];
                }
            }
        }

        public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName.StartsWith("ReactorData"));

        public void Dispose() { }

        sealed class Logger(CapturingLoggerProvider provider, bool capture) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (!capture || logLevel < LogLevel.Warning)
                {
                    return;
                }

                lock (provider._warnings)
                {
                    provider._warnings.Add(formatter(state, exception));
                }
            }
        }
    }
}
