using System.Net;
using System.Reactive.Concurrency;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Nemcache.Service;
using Nemcache.Storage;
using Nemcache.Storage.IO;
using Nemcache.Storage.Persistence;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(o => o.ServiceName = "Nemcache");

// Legacy switch, kept so existing deployments keep working.
if (Environment.GetEnvironmentVariable("NEMCACHE_USE_BITCASK") == "1")
{
    builder.Configuration[$"{NemcacheOptions.SectionName}:{nameof(NemcacheOptions.UseBitcask)}"] = "true";
}

builder.Services.AddOptions<NemcacheOptions>()
    .Bind(builder.Configuration.GetSection(NemcacheOptions.SectionName))
    .Validate(o => o.Port is > 0 and <= 65535, "Nemcache:Port must be a valid TCP port.")
    .Validate(o => Uri.TryCreate(o.HttpPrefix, UriKind.Absolute, out _) && o.HttpPrefix.EndsWith('/'),
        "Nemcache:HttpPrefix must be an absolute URL ending in '/'.")
    .ValidateOnStart();

var options = builder.Configuration.GetSection(NemcacheOptions.SectionName).Get<NemcacheOptions>() ?? new NemcacheOptions();

builder.Services.AddSingleton<IScheduler>(Scheduler.Default);
builder.Services.AddSingleton(sp =>
    new MemCache(sp.GetRequiredService<IOptions<NemcacheOptions>>().Value.Capacity, sp.GetRequiredService<IScheduler>()));
builder.Services.AddSingleton<IMemCache>(sp => sp.GetRequiredService<MemCache>());
builder.Services.AddSingleton<IFileSystem, FileSystemWrapper>();

builder.Services.AddSingleton(sp =>
{
    var scheduler = sp.GetRequiredService<IScheduler>();
    var cache = sp.GetRequiredService<IMemCache>();
    return new RequestDispatcher(scheduler, cache, Service.GetRequestHandlers(scheduler, cache));
});
builder.Services.AddSingleton(sp => new RequestResponseTcpServer(
    IPAddress.Any,
    sp.GetRequiredService<IOptions<NemcacheOptions>>().Value.Port,
    sp.GetRequiredService<RequestDispatcher>()));
builder.Services.AddSingleton(sp =>
{
    var settings = sp.GetRequiredService<IOptions<NemcacheOptions>>().Value;
    var cache = sp.GetRequiredService<IMemCache>();
    var handlers = new Dictionary<string, IHttpHandler>
    {
        { "/cache/(.+)", new CacheRestHttpHandler(cache) },
        { "/static/(.+)", new StaticFileHttpHandler(settings.StaticFileRoot, settings.StaticFileTypes) },
    };
    return new CacheRestServer(handlers, [settings.HttpPrefix + "cache/", settings.HttpPrefix + "static/"]);
});
builder.Services.AddSingleton(sp =>
{
    var settings = sp.GetRequiredService<IOptions<NemcacheOptions>>().Value;
    var cache = sp.GetRequiredService<IMemCache>();
    return new WebSocketServer([settings.HttpPrefix + "sub/"], o => new CacheEntrySubscriptionHandler(cache, o));
});

if (options.UseBitcask)
{
    builder.Services.AddSingleton(sp => new BitcaskStore(sp.GetRequiredService<IFileSystem>(), "data", 10_000_000));
    builder.Services.AddSingleton<ICachePersistence>(sp =>
        new BitcaskPersistence(sp.GetRequiredService<BitcaskStore>(), sp.GetRequiredService<MemCache>()));
}
else
{
    builder.Services.AddSingleton(sp =>
        new CacheRestorer(sp.GetRequiredService<IMemCache>(), sp.GetRequiredService<IFileSystem>(), "cachelog.bin"));
    builder.Services.AddSingleton<ICachePersistence>(sp =>
    {
        var archiver = new StreamArchiver(sp.GetRequiredService<IFileSystem>(), "cachelog.bin", sp.GetRequiredService<MemCache>(), 10000);
        return new StreamPersistence(archiver, sp.GetRequiredService<CacheRestorer>());
    });
}

builder.Services.AddSingleton<Service>();
builder.Services.AddHostedService<Worker>();

builder.Build().Run();
