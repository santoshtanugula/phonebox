using System.Buffers.Binary;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using PhoneBox.Agent;
using Xunit;

/// <summary>The Call coach hears only after a tap that says everyone knows, sends the call only to the servers set, and forgets it at the end.</summary>
public sealed class CoachTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"phonebox-coach-{Guid.NewGuid():N}.json");
    private readonly Channel<DeckAudioPacket> _sound = Channel.CreateUnbounded<DeckAudioPacket>();
    private readonly List<(string Url, string? Auth, string Body)> _sent = [];
    private int _captures;
    private bool _authorized = true;
    private Func<string, (HttpStatusCode, string)> _answer = url => url.Contains("audio") ? (HttpStatusCode.OK, """{"text":"The budget isn't fixed yet."}""")
        : (HttpStatusCode.OK, Chat("""{"quote":"the budget isn't fixed yet","ask":"Who decides it?","covered":[1]}"""));
    private Coach? _coach;

    public void Dispose() { _coach?.Dispose(); try { File.Delete(_path); } catch { } }

    private static string Chat(string content) => JsonSerializer.Serialize(new { choices = new[] { new { message = new { content } } } });

    private sealed class Handler(CoachTests t) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var body = await r.Content!.ReadAsStringAsync(ct);
            lock (t._sent) t._sent.Add((r.RequestUri!.ToString(), r.Headers.Authorization?.ToString(), body));
            var (status, text) = t._answer(r.RequestUri!.ToString());
            return new(status) { Content = new StringContent(text) };
        }
    }

    private void Save(string coach = """ "speechUrl": "http://127.0.0.1:8080", "chatUrl": "http://127.0.0.1:11434", "chatModel": "m", "chatKey": "secret" """, bool control = true) =>
        File.WriteAllText(_path, $$"""
            { "coach": { {{coach}} }, "pages": [ { "id": "p", "title": "P", "widgets": [
                { "id": "c", "type": "coach", "x": 0, "y": 0, "w": 8, "h": 6, "options": { "control": {{(control ? "true" : "false")}}, "topics": ["Problem", "Budget"], "goal": "a first talk" } } ] } ] }
            """);

    private Coach Make(string? unavailable = null, int leaseMs = 45_000) => _coach = new Coach(new ConfigStore(_path), ct => { Interlocked.Increment(ref _captures); return _sound.Reader.ReadAllAsync(ct); },
        _ => Task.FromResult(unavailable), new CoachModel(new Handler(this)), NullLogger.Instance) { CheckMs = 20, HoldMs = 200, LeaseMs = leaseMs };

    private Task<(int Status, string? Error)> Start(Coach c, bool told = true) => c.Start("", "p/c", told, () => _authorized, default);

    private static JsonObject State(Coach c) => JsonSerializer.SerializeToNode(c.State("", "p/c"))!.AsObject();

    private static async Task<JsonObject> Until(Coach c, Func<JsonObject, bool> ok)
    {
        for (var i = 0; i < 500; i++) { var s = State(c); if (ok(s)) return s; await Task.Delay(10); }
        throw new Xunit.Sdk.XunitException("never happened: " + State(c));
    }

    private static DeckAudioPacket Sound(double seconds, double volume = 0.2, int rate = 48000, bool floats = false)
    {
        var n = (int)(seconds * rate);
        var size = floats ? 4 : 2;
        var bytes = new byte[n * 2 * size];
        for (var i = 0; i < n * 2; i++)
        {
            var v = volume * Math.Sin(i / 2 * 2 * Math.PI * 300 / rate);
            if (floats) BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 4), (float)v);
            else BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 2), (short)(v * 32767));
        }
        return new(rate, 2, size * 8, floats ? "IeeeFloat" : "Pcm", Convert.ToBase64String(bytes));
    }

    private void Say() { _sound.Writer.TryWrite(Sound(1)); _sound.Writer.TryWrite(Sound(0.8, 0)); }

    [Fact]
    public async Task NothingIsHeardUntilEveryoneKnowsAndTheWidgetAllowsIt()
    {
        Save(control: false);
        Assert.Equal(403, (await Start(Make())).Status);
        Assert.Equal("off", (string?)State(_coach!)["state"]);
        Save("");
        Assert.Equal(403, (await Start(Make())).Status);
        Assert.Equal("setup", (string?)State(_coach!)["state"]);
        Save();
        Assert.Equal(400, (await Start(Make(), told: false)).Status);
        Assert.Equal((503, "no tools"), await Start(Make("no tools")));
        Assert.Equal(0, _captures);
        Assert.Null(_coach!.State("", "p/other"));
    }

    [Fact]
    public async Task AServerOnTheInternetNeedsItsOwnSwitchAndIsNamed()
    {
        const string online = """ "speechUrl": "https://api.example.com/v1" """;
        Save(online);
        Assert.Equal(403, (await Start(Make())).Status);
        Assert.Equal("online", (string?)State(_coach!)["state"]);
        Save(online + """, "allowOnline": true """);
        Assert.Equal(200, (await Start(Make())).Status);
        Assert.Equal("api.example.com", (string?)State(_coach!)["online"]![0]);
        Assert.Equal("", CoachConfig.CleanUrl("http://api.example.com")); // never in the clear over the internet
        Assert.Equal("http://192.168.1.5:8080", CoachConfig.CleanUrl("192.168.1.5:8080"));
    }

    [Fact]
    public async Task WhatIsSaidBecomesAQuestionAndACoveredTopic()
    {
        Save();
        var c = Make();
        Assert.Equal(200, (await Start(c)).Status);
        Assert.Equal(409, (await Start(c)).Status);
        Say();
        var s = await Until(c, s => s["ask"] is not null);
        Assert.Equal("Who decides it?", (string?)s["ask"]!["text"]);
        Assert.Equal("the budget isn't fixed yet", (string?)s["ask"]!["quote"]);
        Assert.True((bool)s["topics"]![0]!["done"]!);
        Assert.False((bool)s["topics"]![1]!["done"]!);
        lock (_sent)
        {
            Assert.Equal("http://127.0.0.1:8080/v1/audio/transcriptions", _sent[0].Url);
            Assert.Null(_sent[0].Auth); // the chat server's key goes only to the chat server
            Assert.Equal(("http://127.0.0.1:11434/v1/chat/completions", "Bearer secret"), (_sent[1].Url, _sent[1].Auth));
            Assert.Contains("a first talk", _sent[1].Body);
        }
        // by hand wins over the model
        Assert.True(c.Tick("", "p/c", 0, false));
        Assert.False(c.Tick("", "p/c", 9, true));
        Assert.False((bool)State(c)["topics"]![0]!["done"]!);
        // the same question again is not shown twice
        Assert.True(c.Next("", "p/c"));
        await Until(c, _ => { lock (_sent) return _sent.Count >= 3; });
        Assert.Null((await Until(c, s => !(bool)s["thinking"]!))["ask"]);
    }

    [Fact]
    public async Task StopEndsItAndForgets()
    {
        Save();
        var c = Make();
        await Start(c);
        Say();
        await Until(c, s => s["ask"] is not null);
        Assert.False(c.Stop("another phone", "p/c"));
        Assert.True(c.Stop("", "p/c"));
        var s = State(c);
        Assert.Equal("ready", (string?)s["state"]);
        Assert.DoesNotContain("budget isn", s.ToString());
        Assert.False(c.Stop("", "p/c"));
    }

    [Theory]
    [InlineData("option")]
    [InlineData("server")]
    [InlineData("key")]
    [InlineData("silent phone")]
    public async Task ItEndsByItself(string why)
    {
        Save();
        var c = Make(leaseMs: why == "silent phone" ? 100 : 45_000);
        await Start(c);
        if (why == "silent phone") { await Task.Delay(600); Assert.Equal("ready", (string?)State(c)["state"]); return; }
        if (why == "key") _authorized = false;
        else if (why == "option") Save(control: false);
        else Save(""" "speechUrl": "http://127.0.0.1:9999" """);
        File.SetLastWriteTimeUtc(_path, DateTime.UtcNow.AddSeconds(5));
        await Until(c, s => (string?)s["state"] is "ready" or "off");
    }

    [Fact]
    public async Task AFailingServerIsNamedAndTheNextPieceClearsIt()
    {
        Save();
        var good = _answer;
        _answer = _ => (HttpStatusCode.Unauthorized, "");
        var c = Make();
        await Start(c);
        Say();
        var s = await Until(c, s => s["error"] is not null);
        Assert.Equal(("key", "speech"), ((string?)s["error"], (string?)s["errorFrom"]));
        _answer = good;
        Say();
        await Until(c, s => s["ask"] is not null && s["error"] is null);
    }

    [Fact]
    public async Task HeadphonesPluggedInDuringTheCallDoNotEndIt()
    {
        Save();
        var c = _coach = new Coach(new ConfigStore(_path), ct => Interlocked.Increment(ref _captures) == 1 ? Once() : _sound.Reader.ReadAllAsync(ct),
            _ => Task.FromResult<string?>(null), new CoachModel(new Handler(this)), NullLogger.Instance) { CheckMs = 20, HoldMs = 200 };
        static async IAsyncEnumerable<DeckAudioPacket> Once() { await Task.Yield(); yield return Sound(0.1); }
        await Start(c);
        Say();
        await Until(c, s => s["ask"] is not null);
        Assert.Equal(2, _captures);
    }

    [Fact]
    public async Task ASilenceFollowsTheOutputOnlyWhenItChanged()
    {
        Save();
        var output = "speakers";
        var c = _coach = new Coach(new ConfigStore(_path), ct => { Interlocked.Increment(ref _captures); return _sound.Reader.ReadAllAsync(ct); },
            _ => Task.FromResult<string?>(null), new CoachModel(new Handler(this)), NullLogger.Instance) { CheckMs = 20, HoldMs = 200, Output = _ => Task.FromResult<string?>(output) };
        await Start(c);
        await Until(c, _ => _captures == 1);
        for (var i = 0; i < 40; i++) _sound.Writer.TryWrite(new(48000, 2, 16, "Pcm", null));
        Say();
        await Until(c, s => s["ask"] is not null);
        Assert.Equal(1, _captures);
        output = "headphones";
        for (var i = 0; i < 4; i++) _sound.Writer.TryWrite(new(48000, 2, 16, "Pcm", null));
        await Until(c, s => _captures == 2 && (string?)s["state"] == "listening");
        Say();
        await Until(c, s => s["ask"] is not null);
    }

    [Theory]
    [InlineData(48000, false)]
    [InlineData(44100, true)]
    public void SpeechIsCutAtPausesTo16KHzMono(int rate, bool floats)
    {
        var cutter = new SpeechCutter();
        Assert.Empty(cutter.Feed(Sound(2, 0.001, rate, floats))); // line noise
        Assert.Empty(cutter.Feed(Sound(0.1, 0.2, rate, floats))); // a click
        Assert.Empty(cutter.Feed(new(rate, 2, 16, "Pcm", null)));
        Assert.Empty(cutter.Feed(Sound(1.5, 0.2, rate, floats)));
        var wav = Assert.Single(cutter.Feed(Sound(0.7, 0, rate, floats)));
        Assert.Equal(16000, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(24)));
        Assert.Equal(1, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(22)));
        Assert.InRange((wav.Length - 44) / 32000.0, 2.0, 2.4); // the speech and the pause that ended it
        Assert.InRange(cutter.Feed(Sound(25, 0.2, rate, floats)).Count(), 2, 3); // a long speech comes in pieces
    }

    [Theory]
    [InlineData("[BLANK_AUDIO]", "")]
    [InlineData(" (upbeat music) ♪ ", "")]
    [InlineData(" We need it\nby March. ", "We need it by March.")]
    [InlineData("बजट अभी तय नहीं है", "बजट अभी तय नहीं है")]
    public void SoundsAreNotWords(string heard, string shown) => Assert.Equal(shown, CoachModel.Said(heard));

    [Fact]
    public void AQuoteNobodySaidIsNotShown()
    {
        const string said = "The budget isn't fixed yet.";
        Assert.Equal("Budget isn’t fixed", CoachModel.Read("""<think>{x}</think>```json {"quote":"Budget isn’t fixed","ask":"Who decides?","covered":[2,7,"1"]} ```""", said, 2)!.Quote);
        Assert.Equal([1], CoachModel.Read("""{"covered":[2,7,"1"]}""", said, 2)!.Covered);
        Assert.Equal("", CoachModel.Read("""{"quote":"we have fifty thousand","ask":"Who decides?"}""", said, 2)!.Quote);
        Assert.Equal("", CoachModel.Read(JsonSerializer.Serialize(new { ask = new string('a', 200) }), said, 2)!.Ask);
        Assert.Null(CoachModel.Read("Who decides?", said, 2));
        Assert.Null(CoachModel.Read("[{]}", said, 2));
    }

    [Theory]
    [InlineData("http://h:1", "http://h:1/v1/chat/completions")]
    [InlineData("https://h/v1/", "https://h/v1/chat/completions")]
    [InlineData("https://h/v1beta/openai/", "https://h/v1beta/openai/chat/completions")]
    public void TheVersionIsAddedOnce(string url, string full) => Assert.Equal(full, CoachModel.Endpoint(url, "chat/completions").ToString());

    [Fact]
    public void TheKeysNeverLeaveAndFollowTheirAddress()
    {
        var stored = new CoachConfig { SpeechUrl = "http://127.0.0.1:1", SpeechKey = "a", ChatUrl = "http://127.0.0.1:2", ChatKey = "b" };
        var page = JsonSerializer.SerializeToNode(new { coach = new { speechKey = "a", chatKey = (string?)null } })!.AsObject();
        CoachConfig.Redact(page);
        Assert.Equal("""{"coach":{"speechKeySet":true,"chatKeySet":false}}""", page.ToJsonString());
        var moved = new AgentConfig { Coach = new() { SpeechUrl = "127.0.0.1:1", ChatUrl = "http://127.0.0.1:3" } };
        Assert.True(CoachConfig.KeepKeys(moved, stored));
        Assert.Equal(("a", null), (moved.Coach.SpeechKey, moved.Coach.ChatKey));
        Assert.DoesNotContain("speechUrl", JsonSerializer.Serialize(new AgentConfig { Coach = stored }.ToPublic()), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OnlyThePairedPhoneReachesIt()
    {
        foreach (var path in (string[])["/api/coach", "/api/coach/start", "/api/coach/stop", "/api/coach/next", "/api/coach/tick"])
        {
            Assert.True(Lan.AllowedOverLan(new PathString(path)));
            Assert.False(BrowserPanel.AllowedForBrowser(new PathString(path), "GET"));
        }
        Assert.False(Lan.AllowedOverLan(new PathString("/api/coach/other")));
    }
}
