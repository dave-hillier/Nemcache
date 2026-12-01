using System.Reactive.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Nemcache.Storage;
using Nemcache.Storage.Notifications;
using Nemcache.Storage.Reactive;

namespace Nemcache.Service;

/// <summary>
/// Handles the JSON subscription protocol spoken over the WebSocket endpoint.
/// Clients send <c>{"command":"subscribe","key":"k"}</c> or <c>{"command":"unsubscribe","key":"k"}</c>
/// and receive confirmations followed by a stream of value/remove notifications for the key.
/// </summary>
internal sealed class CacheEntrySubscriptionHandler : IDisposable
{
    private readonly IMemCache _cache;
    private readonly IObserver<string> _responseObserver;
    private readonly Dictionary<string, IDisposable> _subscriptions = new();

    public CacheEntrySubscriptionHandler(IMemCache cache, IObserver<string> responseObserver)
    {
        _cache = cache;
        _responseObserver = responseObserver;
    }

    public void HandleMessage(string command)
    {
        SubscriptionCommand? cmd;
        try
        {
            cmd = JsonSerializer.Deserialize(command, SubscriptionJsonContext.Protocol.SubscriptionCommand);
        }
        catch (JsonException)
        {
            Send(new SubscriptionResponse("", "ERROR"));
            return;
        }

        switch (cmd?.Command)
        {
            case "subscribe":
                Subscribe(cmd.Key);
                break;
            case "unsubscribe":
                Unsubscribe(cmd.Key ?? "");
                break;
            //TODO: unknown cmd
        }
    }

    private void Unsubscribe(string key)
    {
        if (_subscriptions.Remove(key, out var subscription))
        {
            subscription.Dispose();
            Send(new SubscriptionResponse(key, "UNSUBSCRIBED"));
        }
        else
        {
            Send(new SubscriptionResponse(key, "ERROR"));
        }
    }

    private void Subscribe(string? key)
    {
        if (string.IsNullOrEmpty(key))
        {
            Send(new SubscriptionResponse("", "ERROR"));
            return;
        }

        Send(new SubscriptionResponse(key, "OK"));

        var notifications = _cache.Notifications;
        if (_cache.TryGet(key, out var cacheEntry))
        {
            var current = new StoreNotification
            {
                Key = key,
                Data = cacheEntry.Data,
                EventId = cacheEntry.EventId,
                Expiry = cacheEntry.Expiry,
                Flags = cacheEntry.Flags,
                Operation = StoreOperation.Add
            };
            // TODO: must be a simpler way of doing this...
            notifications = Observable.Return<ICacheNotification>(current).Combine(notifications);
        }

        _subscriptions[key] = notifications
            .OfType<IKeyCacheNotification>()
            .Where(k => k.Key == key)
            .Select(ToJson)
            .Subscribe(_responseObserver);
    }

    private static string ToJson(IKeyCacheNotification notification) => notification switch
    {
        StoreNotification store => Serialize(new ValueMessage(store.Key, Encoding.UTF8.GetString(store.Data))),
        RemoveNotification remove => Serialize(new RemoveMessage(remove.Key)),
        _ => string.Empty
    };

    private void Send(SubscriptionResponse response) => _responseObserver.OnNext(Serialize(response));

    private static string Serialize<T>(T value) =>
        JsonSerializer.Serialize(value, typeof(T), SubscriptionJsonContext.Protocol);

    public void Dispose()
    {
        foreach (var subscription in _subscriptions.Values)
        {
            subscription.Dispose();
        }
        _subscriptions.Clear();
    }
}

internal sealed record SubscriptionCommand(string? Command, string? Key);

internal sealed record SubscriptionResponse(string Subscription, string Response);

internal sealed record ValueMessage(string Value, string Data);

internal sealed record RemoveMessage(string Remove);

[JsonSerializable(typeof(SubscriptionCommand))]
[JsonSerializable(typeof(SubscriptionResponse))]
[JsonSerializable(typeof(ValueMessage))]
[JsonSerializable(typeof(RemoveMessage))]
internal sealed partial class SubscriptionJsonContext : JsonSerializerContext
{
    // Cached values are arbitrary text, so don't \u-escape non-ASCII or HTML-sensitive characters:
    // the payload goes over a WebSocket text frame, never into HTML.
    public static SubscriptionJsonContext Protocol { get; } = new(new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    });
}
