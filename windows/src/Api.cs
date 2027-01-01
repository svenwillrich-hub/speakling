using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Speakling;

sealed class ApiException : Exception
{
    public int Status { get; }
    public ApiException(int status, string message) : base(message) { Status = status; }
    public bool LoggedOut => Status == 401;
    /// <summary>Lohnt ein neuer Versuch? Status 0 heißt: keine Verbindung.</summary>
    public bool Temporary => Status is 0 or 401 or >= 500;
}

sealed class Transcript
{
    public string Text = "";
    public double Audio, Upload, Decode, Recognize;
    public int? Tokens;
    public Sentence[] Lines; // nur auf Wunsch
}

/// <summary>Dieselbe Schnittstelle wie die Website, dadurch derselbe Verlauf.</summary>
sealed class Api
{
    readonly Settings settings;
    readonly HttpClient http = new(new HttpClientHandler { UseCookies = false }) { Timeout = TimeSpan.FromMinutes(3) };

    public Api(Settings settings) { this.settings = settings; }

    public bool SignedIn => settings.Server != "" && settings.Cookie != "";

    static JavaScriptSerializer Json => new() { MaxJsonLength = int.MaxValue };

    async Task<HttpResponseMessage> Send(HttpMethod method, string path, HttpContent body, CancellationToken stop, bool stream = false)
    {
        try
        {
            var r = new HttpRequestMessage(method, settings.Server.TrimEnd('/') + path) { Content = body };
            if (settings.Cookie != "") r.Headers.Add("Cookie", settings.Cookie);
            var a = await http.SendAsync(r, stream ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead, stop).ConfigureAwait(false);
            if (a.Headers.TryGetValues("Set-Cookie", out var set))
            {
                var cookie = set.Select(s => s.Split(';')[0]).FirstOrDefault(s => s.StartsWith("speakling=") && s.Length > 20);
                if (cookie != null) { settings.Cookie = cookie; settings.Save(); }
            }
            if (a.IsSuccessStatusCode) return a;
            var text = await a.Content.ReadAsStringAsync().ConfigureAwait(false);
            string detail = null;
            try { detail = (Json.DeserializeObject(text) as Dictionary<string, object>)?["detail"] as string; } catch { /* keine Meldung dabei */ }
            throw new ApiException((int)a.StatusCode, detail ?? $"Der Server meldet Fehler {(int)a.StatusCode}.");
        }
        catch (Exception e) when (e is HttpRequestException or IOException or WebException || (e is TaskCanceledException && !stop.IsCancellationRequested))
        {
            throw new ApiException(0, "Keine Verbindung zum Server.");
        }
        catch (Exception e) when (e is UriFormatException or InvalidOperationException or ArgumentException)
        {
            throw new ApiException(400, "Die Adresse stimmt nicht.");
        }
    }

    /// <summary>Fehlt bei älteren Servern.</summary>
    static int? Number(Dictionary<string, object> m, string key) => m.TryGetValue(key, out var v) && v != null ? Convert.ToInt32(v) : null;

    static StringContent Body(object o) => new(Json.Serialize(o), Encoding.UTF8, "application/json");

    public async Task Login(string server, string name, string password)
    {
        server = server.Trim().TrimEnd('/');
        if (!server.Contains("://")) server = "https://" + server;
        if (!Uri.TryCreate(server, UriKind.Absolute, out var uri) || (uri.Scheme != "https" && !uri.IsLoopback))
            throw new ApiException(400, "Bitte eine Adresse mit https:// angeben.");
        settings.Server = server;
        settings.Cookie = "";
        await Send(HttpMethod.Post, "/api/login", Body(new { name, password }), default).ConfigureAwait(false);
        await Check().ConfigureAwait(false);
    }

    /// <summary>Prüft die Anmeldung und verlängert sie nebenbei.</summary>
    public async Task Check()
    {
        var r = await Send(HttpMethod.Get, "/api/me", null, default).ConfigureAwait(false);
        Dictionary<string, object> me = null;
        try { me = Json.DeserializeObject(await r.Content.ReadAsStringAsync().ConfigureAwait(false)) as Dictionary<string, object>; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { /* unten */ }
        settings.Name = me != null && me.TryGetValue("name", out var name) && name is string s ? s : throw new ApiException(400, "Unter dieser Adresse läuft kein Speakling.");
        settings.Invited = me.TryGetValue("own_password", out var own) && own is false;
        settings.Save();
    }

    public void Logout() { settings.Cookie = ""; settings.Save(); }

    /// <summary>Gleich wird gesprochen: Verbindung und Server laufen so lange schon an. Klappt es nicht, macht das nichts.</summary>
    public async Task Warm(bool polish)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try { (await Send(HttpMethod.Post, "/api/warm?polish=" + (polish ? "true" : "false"), null, limit.Token).ConfigureAwait(false)).Dispose(); }
        catch (Exception e) when (e is ApiException or OperationCanceledException) { /* älterer Server oder keine Verbindung */ }
    }

    /// <summary>slow meldet, warum der Server länger braucht, siehe Hint.cs.</summary>
    public async Task<Transcript> Transcribe(float[] samples, Action<int, double> step, CancellationToken stop, bool lines = false, Action<string> slow = null)
    {
        var t = new Transcript { Audio = samples.Length / (double)Chunker.Rate };
        if (Chunker.Silent(samples)) return t;
        var clock = Stopwatch.StartNew();
        var body = new ByteArrayContent(Chunker.Wav(Chunker.Boost(samples)));
        body.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        using var r = await Send(HttpMethod.Post, "/api/transcribe" + (lines ? "?lines=1" : ""), body, stop, true).ConfigureAwait(false);
        try
        {
            using var reader = new StreamReader(await r.Content.ReadAsStreamAsync().ConfigureAwait(false), Encoding.UTF8);
            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (line == "") continue;
                var m = (Dictionary<string, object>)Json.DeserializeObject(line);
                switch ((string)m["step"])
                {
                    case "received": step(Steps.Upload, t.Upload = clock.Elapsed.TotalMilliseconds); break;
                    case "decoded": step(Steps.Decode, t.Decode = Convert.ToDouble(m["ms"])); break;
                    case "slow": slow?.Invoke(m["reason"] as string); break;
                    case "done": step(Steps.Recognize, t.Recognize = Convert.ToDouble(m["ms"])); t.Text = (string)m["text"]; t.Tokens = Number(m, "tokens"); t.Lines = Sentences(m); return t;
                    case "error": throw new ApiException(m.ContainsKey("retry") ? 500 : 422, (string)m["detail"]);
                }
            }
        }
        catch (Exception e) when (e is IOException or HttpRequestException or WebException) { /* unten */ }
        stop.ThrowIfCancellationRequested();
        throw new ApiException(0, "Keine Verbindung zum Server.");
    }

    static Sentence[] Sentences(Dictionary<string, object> m) => !m.TryGetValue("lines", out var all) || all is not object[] list ? null
        : list.Cast<Dictionary<string, object>>().Select(d => new Sentence
        {
            Start = Convert.ToDouble(d["start"]), End = Convert.ToDouble(d["end"]), Text = (string)d["text"],
            Voice = d.TryGetValue("voice", out var v) ? Sentence.Direction(v as string) : null,
        }).ToArray();

    public Task Rename(int id, int line, string name) => Send(HttpMethod.Put, $"/api/recordings/{id}/speaker", Body(new { line, name }), default);

    /// <summary>Glättet den Text. Null heißt: hat nicht geklappt, das Original bleibt.</summary>
    public async Task<(string Text, int? In, int? Out)> Polish(string text, CancellationToken stop)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            var r = await Send(HttpMethod.Post, "/api/polish", Body(new { text }), limit.Token).ConfigureAwait(false);
            var d = (Dictionary<string, object>)Json.DeserializeObject(await r.Content.ReadAsStringAsync().ConfigureAwait(false));
            return (d["text"] as string is { Length: > 0 } t ? t : null, Number(d, "tokens_in"), Number(d, "tokens_out"));
        }
        catch (ApiException e) { Log.Write("Glätten: " + e.Message); if (e.Status == 501) throw; }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { Log.Write("Glätten: dauerte zu lange"); }
        return default;
    }

    /// <summary>Nimmt ein Wort ins eigene Wörterbuch auf und liefert es so, wie es dort steht.</summary>
    public async Task<string> Remember(string word)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var r = await Send(HttpMethod.Post, "/api/words", Body(new { word }), limit.Token).ConfigureAwait(false);
        return (string)((Dictionary<string, object>)Json.DeserializeObject(await r.Content.ReadAsStringAsync().ConfigureAwait(false)))["word"];
    }

    /// <summary>Legt einen Eintrag im Verlauf an oder schreibt ihn fort. Liefert die Nummer.</summary>
    public async Task<int> Store(int? id, object entry)
    {
        var r = await Send(id == null ? HttpMethod.Post : HttpMethod.Put, "/api/recordings" + (id == null ? "" : "/" + id), Body(entry), default).ConfigureAwait(false);
        return Convert.ToInt32(((Dictionary<string, object>)Json.DeserializeObject(await r.Content.ReadAsStringAsync().ConfigureAwait(false)))["id"]);
    }
}
