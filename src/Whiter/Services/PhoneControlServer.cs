using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Whiter.Services;

/// <summary>What the companion page is allowed to change.</summary>
public sealed class PhoneCommand
{
    public string Type { get; set; } = "set";

    public int? Saturation { get; set; }
    public int? Vibrance { get; set; }
    public double? Hue { get; set; }
    public double? Contrast { get; set; }
    public double? Gamma { get; set; }

    /// <summary>Preset name for <c>type = "preset"</c>.</summary>
    public string? Preset { get; set; }
}

/// <summary>Snapshot pushed to the phone.</summary>
public sealed class PhoneState
{
    public int Saturation { get; set; }
    public int Vibrance { get; set; }
    public double Hue { get; set; }
    public double Contrast { get; set; } = 100;
    public double Gamma { get; set; } = 1;
    public string? ActivePreset { get; set; }
    public List<string> Presets { get; set; } = new();
    public bool Enabled { get; set; } = true;
}

/// <summary>
/// LAN-only companion server (Feature 9). No cloud, no account, no outbound
/// connection of any kind — it listens and answers, it never dials out.
///
/// Why a hand-written TCP/WebSocket server instead of <c>HttpListener</c> or
/// Kestrel:
///   • <c>HttpListener</c> needs a URL ACL (<c>netsh http add urlacl</c>) or
///     administrator rights; Color Optimizer's manifest is <c>asInvoker</c> and it must
///     never ask for elevation, so HttpListener would fail with AccessDenied on
///     a stock machine;
///   • Kestrel means an ASP.NET Core framework reference, i.e. another runtime
///     the user has to have installed.
/// A <see cref="TcpListener"/> needs neither. The cost is that the HTTP request
/// parser and the WebSocket framing below are ours, so they stay deliberately
/// small: GET only, no chunked bodies, small text frames, no extensions.
///
/// Security model: a fresh 128-bit token per start, required on every request
/// and on the WebSocket URL. It is printed only inside the app. It is not a
/// strong secret against someone already on the same LAN who can see the
/// screen — it stops a random device on the network from driving your colours,
/// which is the actual threat here.
/// </summary>
public sealed class PhoneControlServer : IDisposable
{
    private const string WebSocketGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

    private readonly object _gate = new();
    private readonly List<NetworkStream> _sockets = new();
    private readonly Func<PhoneState> _stateProvider;
    private readonly Action<PhoneCommand> _commandHandler;

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;
    private bool _disposed;

    public PhoneControlServer(Func<PhoneState> stateProvider, Action<PhoneCommand> commandHandler)
    {
        _stateProvider = stateProvider ?? throw new ArgumentNullException(nameof(stateProvider));
        _commandHandler = commandHandler ?? throw new ArgumentNullException(nameof(commandHandler));
    }

    public bool IsRunning { get; private set; }

    public string? Token { get; private set; }

    public int Port { get; private set; }

    /// <summary>The URL to type into the phone, including the session token.</summary>
    public string? Url { get; private set; }

    /// <summary>Binds a port and starts accepting. Returns false if no port could be bound.</summary>
    public bool Start(int preferredPort = 0)
    {
        lock (_gate)
        {
            if (_disposed || IsRunning)
                return IsRunning;

            Token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

            _listener = TryBind(preferredPort) ?? TryBind(0);
            if (_listener == null)
                return false;

            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            Url = $"http://{GetLanAddress()}:{Port}/?t={Token}";

            _cts = new CancellationTokenSource();
            IsRunning = true;

            var token = _cts.Token;
            _acceptTask = Task.Run(() => AcceptLoopAsync(token));
            return true;
        }
    }

    private static TcpListener? TryBind(int port)
    {
        for (int attempt = 0; attempt < 8; attempt++)
        {
            int candidate = port > 0 ? port : Random.Shared.Next(45000, 55000);

            try
            {
                var listener = new TcpListener(IPAddress.Any, candidate);
                listener.Start();
                return listener;
            }
            catch (SocketException)
            {
                if (port > 0)
                    return null; // An explicit port that is taken is not worth retrying.
            }
            catch
            {
                return null;
            }
        }

        return null;
    }

    public void Stop()
    {
        List<NetworkStream> toClose;

        lock (_gate)
        {
            if (!IsRunning)
                return;

            IsRunning = false;

            try
            {
                _cts?.Cancel();
            }
            catch
            {
                // Ignore.
            }

            try
            {
                _listener?.Stop();
            }
            catch
            {
                // Ignore.
            }

            _listener = null;

            toClose = new List<NetworkStream>(_sockets);
            _sockets.Clear();
        }

        foreach (var socket in toClose)
            CloseQuietly(socket);

        _cts?.Dispose();
        _cts = null;
        Url = null;
    }

    private async Task AcceptLoopAsync(CancellationToken token)
    {
        var listener = _listener;
        if (listener == null)
            return;

        while (!token.IsCancellationRequested)
        {
            TcpClient client;

            try
            {
                client = await listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch
            {
                if (token.IsCancellationRequested)
                    return;

                continue;
            }

            _ = Task.Run(() => HandleClientAsync(client, token), token);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken token)
    {
        NetworkStream? stream = null;

        try
        {
            client.NoDelay = true;
            stream = client.GetStream();
            client.ReceiveTimeout = 15000;
            client.SendTimeout = 15000;

            var request = await ReadRequestAsync(stream, token).ConfigureAwait(false);
            if (request == null)
                return;

            string path = request.Value.Path;
            string query = request.Value.Query;
            var parameters = ParseQuery(query);

            if (!HasValidToken(parameters))
            {
                await WriteResponseAsync(stream, 401, "Unauthorized", "text/plain; charset=utf-8",
                    Encoding.UTF8.GetBytes("Invalid or missing session token. Open Color Optimizer and scan the URL again."),
                    token).ConfigureAwait(false);
                return;
            }

            if (request.Value.IsWebSocket && path == "/ws")
            {
                await HandleWebSocketAsync(stream, request.Value.Headers, client, token).ConfigureAwait(false);
                return;
            }

            switch (path)
            {
                case "/":
                    await WriteResponseAsync(stream, 200, "OK", "text/html; charset=utf-8",
                        Encoding.UTF8.GetBytes(CompanionPage), token).ConfigureAwait(false);
                    break;

                case "/state":
                    await WriteResponseAsync(stream, 200, "OK", "application/json; charset=utf-8",
                        Encoding.UTF8.GetBytes(SerializeState()), token).ConfigureAwait(false);
                    break;

                default:
                    await WriteResponseAsync(stream, 404, "Not Found", "text/plain; charset=utf-8",
                        Encoding.UTF8.GetBytes("Not found."), token).ConfigureAwait(false);
                    break;
            }
        }
        catch
        {
            // A dropped phone connection is routine, not an error.
        }
        finally
        {
            CloseQuietly(stream);
            try
            {
                client.Dispose();
            }
            catch
            {
                // Ignore.
            }
        }
    }

    // ------------------------------------------------------------ WebSocket --

    private async Task HandleWebSocketAsync(NetworkStream stream, Dictionary<string, string> headers, TcpClient client, CancellationToken token)
    {
        if (!headers.TryGetValue("sec-websocket-key", out var key) || string.IsNullOrWhiteSpace(key))
            return;

        string accept;
        byte[] hash;

        using (var sha1 = SHA1.Create())
            hash = sha1.ComputeHash(Encoding.UTF8.GetBytes(key + WebSocketGuid));

        accept = Convert.ToBase64String(hash);

        var handshake = "HTTP/1.1 101 Switching Protocols\r\n" +
                        "Upgrade: websocket\r\n" +
                        "Connection: Upgrade\r\n" +
                        $"Sec-WebSocket-Accept: {accept}\r\n\r\n";

        var handshakeBytes = Encoding.UTF8.GetBytes(handshake);
        await stream.WriteAsync(handshakeBytes, 0, handshakeBytes.Length, token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);

        lock (_gate)
            _sockets.Add(stream);

        // Push the current state immediately so the page paints without asking.
        await SendTextAsync(stream, SerializeState(), token).ConfigureAwait(false);

        var buffer = new byte[2];

        while (!token.IsCancellationRequested)
        {
            if (!await ReadExactAsync(stream, buffer, 2, token).ConfigureAwait(false))
                break;

            int opcode = buffer[0] & 0x0F;
            bool masked = (buffer[1] & 0x80) != 0;
            long length = buffer[1] & 0x7F;

            if (length == 126)
            {
                var ext = new byte[2];
                if (!await ReadExactAsync(stream, ext, 2, token).ConfigureAwait(false))
                    break;
                length = (ext[0] << 8) | ext[1];
            }
            else if (length == 127)
            {
                var ext = new byte[8];
                if (!await ReadExactAsync(stream, ext, 8, token).ConfigureAwait(false))
                    break;

                length = 0;
                for (int i = 0; i < 8; i++)
                    length = (length << 8) | ext[i];
            }

            if (length < 0 || length > 64 * 1024)
                break; // Refuse absurd frames rather than buffering them.

            var mask = new byte[4];
            if (masked && !await ReadExactAsync(stream, mask, 4, token).ConfigureAwait(false))
                break;

            var payload = new byte[length];
            if (length > 0 && !await ReadExactAsync(stream, payload, (int)length, token).ConfigureAwait(false))
                break;

            if (masked)
            {
                for (int i = 0; i < payload.Length; i++)
                    payload[i] ^= mask[i % 4];
            }

            switch (opcode)
            {
                case 0x1: // text
                    HandleMessage(Encoding.UTF8.GetString(payload));
                    await SendTextAsync(stream, SerializeState(), token).ConfigureAwait(false);
                    break;

                case 0x8: // close
                    return;

                case 0x9: // ping -> pong
                    await SendFrameAsync(stream, 0x8A, payload, token).ConfigureAwait(false);
                    break;

                default:
                    break; // pong and binary are ignored.
            }
        }

        lock (_gate)
            _sockets.Remove(stream);
    }

    private void HandleMessage(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;

            var command = new PhoneCommand
            {
                Type = root.TryGetProperty("type", out var type) ? (type.GetString() ?? "set") : "set"
            };

            if (root.TryGetProperty("saturation", out var saturation) && saturation.TryGetInt32(out int s))
                command.Saturation = Math.Clamp(s, 100, 300);

            if (root.TryGetProperty("vibrance", out var vibrance) && vibrance.TryGetInt32(out int v))
                command.Vibrance = Math.Clamp(v, 0, 100);

            if (root.TryGetProperty("hue", out var hue) && hue.TryGetDouble(out double h))
                command.Hue = Math.Clamp(h, -180, 180);

            if (root.TryGetProperty("contrast", out var contrast) && contrast.TryGetDouble(out double c))
                command.Contrast = Math.Clamp(c, 50, 200);

            if (root.TryGetProperty("gamma", out var gamma) && gamma.TryGetDouble(out double g))
                command.Gamma = Math.Clamp(g, 0.5, 2.5);

            if (root.TryGetProperty("preset", out var preset))
                command.Preset = preset.GetString();

            _commandHandler(command);
        }
        catch
        {
            // A malformed command is ignored; the phone gets the unchanged state back.
        }
    }

    /// <summary>Pushes the current state to every connected phone.</summary>
    public void BroadcastState()
    {
        List<NetworkStream> targets;
        lock (_gate)
            targets = new List<NetworkStream>(_sockets);

        var json = SerializeState();

        foreach (var socket in targets)
        {
            try
            {
                var frame = BuildFrame(0x1, Encoding.UTF8.GetBytes(json));
                socket.Write(frame, 0, frame.Length);
                socket.Flush();
            }
            catch
            {
                lock (_gate)
                    _sockets.Remove(socket);
                CloseQuietly(socket);
            }
        }
    }

    /// <summary>Drops every connected phone (the "Disconnect" button).</summary>
    public void DisconnectClients()
    {
        List<NetworkStream> toClose;

        lock (_gate)
        {
            toClose = new List<NetworkStream>(_sockets);
            _sockets.Clear();
        }

        foreach (var socket in toClose)
            CloseQuietly(socket);
    }

    // ------------------------------------------------------------ plumbing ---

    private string SerializeState()
    {
        PhoneState state;

        try
        {
            state = _stateProvider();
        }
        catch
        {
            state = new PhoneState();
        }

        return JsonSerializer.Serialize(new
        {
            saturation = state.Saturation,
            vibrance = state.Vibrance,
            hue = state.Hue,
            contrast = state.Contrast,
            gamma = state.Gamma,
            activePreset = state.ActivePreset,
            presets = state.Presets,
            enabled = state.Enabled
        });
    }

    private bool HasValidToken(Dictionary<string, string> parameters)
    {
        if (string.IsNullOrEmpty(Token))
            return false;

        return parameters.TryGetValue("t", out var provided)
               && string.Equals(provided, Token, StringComparison.Ordinal);
    }

    private async Task<bool> ReadExactAsync(NetworkStream stream, byte[] buffer, int count, CancellationToken token)
    {
        int offset = 0;
        while (offset < count)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(offset, count - offset), token).ConfigureAwait(false);
            if (read <= 0)
                return false;

            offset += read;
        }

        return true;
    }

    private async Task SendTextAsync(NetworkStream stream, string text, CancellationToken token) =>
        await SendFrameAsync(stream, 0x1, Encoding.UTF8.GetBytes(text), token).ConfigureAwait(false);

    private async Task SendFrameAsync(NetworkStream stream, int opcode, byte[] payload, CancellationToken token)
    {
        var frame = BuildFrame(opcode, payload);
        await stream.WriteAsync(frame, 0, frame.Length, token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }

    private static byte[] BuildFrame(int opcode, byte[] payload)
    {
        using var memory = new MemoryStream();

        memory.WriteByte((byte)(0x80 | opcode));

        if (payload.Length < 126)
        {
            memory.WriteByte((byte)payload.Length);
        }
        else if (payload.Length <= 0xFFFF)
        {
            memory.WriteByte(126);
            memory.WriteByte((byte)(payload.Length >> 8));
            memory.WriteByte((byte)(payload.Length & 0xFF));
        }
        else
        {
            memory.WriteByte(127);
            for (int shift = 56; shift >= 0; shift -= 8)
                memory.WriteByte((byte)((long)payload.Length >> shift));
        }

        memory.Write(payload, 0, payload.Length);
        return memory.ToArray();
    }

    private async Task WriteResponseAsync(NetworkStream stream, int status, string reason, string contentType, byte[] body, CancellationToken token)
    {
        var header = $"HTTP/1.1 {status} {reason}\r\n" +
                     $"Content-Type: {contentType}\r\n" +
                     $"Content-Length: {body.Length}\r\n" +
                     "Cache-Control: no-store\r\n" +
                     "Connection: close\r\n\r\n";

        var headerBytes = Encoding.UTF8.GetBytes(header);
        await stream.WriteAsync(headerBytes, 0, headerBytes.Length, token).ConfigureAwait(false);
        await stream.WriteAsync(body, 0, body.Length, token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }

    private readonly struct RequestInfo
    {
        public RequestInfo(string path, string query, Dictionary<string, string> headers)
        {
            Path = path;
            Query = query;
            Headers = headers;
        }

        public string Path { get; }
        public string Query { get; }
        public Dictionary<string, string> Headers { get; }

        public bool IsWebSocket =>
            Headers.TryGetValue("upgrade", out var upgrade) &&
            string.Equals(upgrade, "websocket", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<RequestInfo?> ReadRequestAsync(NetworkStream stream, CancellationToken token)
    {
        var builder = new StringBuilder();
        var buffer = new byte[2048];

        while (builder.Length < 16384)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), token).ConfigureAwait(false);
            if (read <= 0)
                return null;

            builder.Append(Encoding.UTF8.GetString(buffer, 0, read));

            if (builder.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
                break;
        }

        var text = builder.ToString();
        var lines = text.Split("\r\n");

        if (lines.Length == 0)
            return null;

        var requestLine = lines[0].Split(' ');
        if (requestLine.Length < 2 || !requestLine[0].StartsWith("GET", StringComparison.OrdinalIgnoreCase))
            return null;

        var target = requestLine[1];
        string path = target;
        string query = string.Empty;

        int questionMark = target.IndexOf('?');
        if (questionMark >= 0)
        {
            path = target.Substring(0, questionMark);
            query = target.Substring(questionMark + 1);
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 1; i < lines.Length; i++)
        {
            int colon = lines[i].IndexOf(':');
            if (colon <= 0)
                continue;

            var name = lines[i].Substring(0, colon).Trim();
            var value = lines[i].Substring(colon + 1).Trim();

            if (name.Length > 0)
                headers[name] = value;
        }

        return new RequestInfo(path, query, headers);
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (string.IsNullOrEmpty(query))
            return result;

        foreach (var pair in query.Split('&'))
        {
            if (pair.Length == 0)
                continue;

            int equals = pair.IndexOf('=');
            if (equals <= 0)
                continue;

            var name = Uri.UnescapeDataString(pair.Substring(0, equals));
            var value = Uri.UnescapeDataString(pair.Substring(equals + 1));
            result[name] = value;
        }

        return result;
    }

    private static string GetLanAddress()
    {
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up)
                    continue;

                if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;

                foreach (var address in nic.GetIPProperties().UnicastAddresses)
                {
                    if (address.Address.AddressFamily != AddressFamily.InterNetwork)
                        continue;

                    var text = address.Address.ToString();
                    if (!text.StartsWith("169.254.", StringComparison.Ordinal))
                        return text;
                }
            }
        }
        catch
        {
            // Fall through to loopback.
        }

        return "127.0.0.1";
    }

    private static void CloseQuietly(NetworkStream? stream)
    {
        try
        {
            stream?.Dispose();
        }
        catch
        {
            // Ignore.
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        Stop();
    }

    /// <summary>
    /// The companion page. Inline, dependency-free, no external requests — it
    /// must work on a phone with no internet, and it must not leak a request to
    /// any third party.
    /// </summary>
    private const string CompanionPage = """
<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1, viewport-fit=cover">
<title>Color Optimizer</title>
<style>
  :root { color-scheme: dark; }
  * { box-sizing: border-box; -webkit-tap-highlight-color: transparent; }
  body { margin:0; font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, sans-serif;
         background:#0D0F14; color:#EAECF2; padding:20px 18px 40px; }
  h1 { font-size:22px; margin:0 0 2px; }
  .sub { color:#939AA8; font-size:13px; margin-bottom:22px; }
  .card { background:#181C24; border:1px solid #262C38; border-radius:14px; padding:16px; margin-bottom:14px; }
  .row { margin-bottom:18px; }
  .row:last-child { margin-bottom:0; }
  .label { display:flex; justify-content:space-between; font-size:13.5px; margin-bottom:8px; }
  .value { color:#B9A5FF; font-variant-numeric: tabular-nums; }
  input[type=range] { width:100%; height:34px; -webkit-appearance:none; background:transparent; }
  input[type=range]::-webkit-slider-runnable-track { height:8px; border-radius:4px; background:#262C38; }
  input[type=range]::-webkit-slider-thumb { -webkit-appearance:none; width:26px; height:26px; margin-top:-9px;
       border-radius:50%; background:#7B5CFF; border:4px solid #fff; }
  select, button { width:100%; padding:13px; border-radius:10px; border:1px solid #262C38;
       background:#1F242E; color:#EAECF2; font-size:15px; }
  button.primary { background:#7B5CFF; border-color:#7B5CFF; font-weight:600; margin-top:10px; }
  #status { text-align:center; font-size:12.5px; color:#939AA8; margin-top:6px; }
  .on { color:#3DDC97; }
  .off { color:#FF6B6B; }
</style>
</head>
<body>
  <h1>Color Optimizer</h1>
  <div class="sub">Saturation to 300%. Every game. Free forever.</div>

  <div class="card">
    <div class="row">
      <div class="label"><span>Saturation</span><span class="value" id="vSat">100%</span></div>
      <input type="range" id="sat" min="100" max="300" step="1" value="100">
    </div>
    <div class="row">
      <div class="label"><span>Vibrance</span><span class="value" id="vVib">0</span></div>
      <input type="range" id="vib" min="0" max="100" step="1" value="0">
    </div>
    <div class="row">
      <div class="label"><span>Hue</span><span class="value" id="vHue">0°</span></div>
      <input type="range" id="hue" min="-180" max="180" step="1" value="0">
    </div>
    <div class="row">
      <div class="label"><span>Contrast</span><span class="value" id="vCon">100%</span></div>
      <input type="range" id="con" min="50" max="200" step="1" value="100">
    </div>
    <div class="row">
      <div class="label"><span>Gamma</span><span class="value" id="vGam">1.00</span></div>
      <input type="range" id="gam" min="0.5" max="2.5" step="0.01" value="1">
    </div>
  </div>

  <div class="card">
    <select id="preset"><option value="">Presets…</option></select>
    <button class="primary" id="reset">Reset to neutral</button>
  </div>

  <div id="status">Connecting…</div>

<script>
(function () {
  var token = new URLSearchParams(location.search).get('t') || '';
  var status = document.getElementById('status');
  var socket = null;

  function $(id) { return document.getElementById(id); }

  function paint(s) {
    if (!s) return;
    if (document.activeElement !== $('sat')) $('sat').value = s.saturation;
    if (document.activeElement !== $('vib')) $('vib').value = s.vibrance;
    if (document.activeElement !== $('hue')) $('hue').value = s.hue;
    if (document.activeElement !== $('con')) $('con').value = s.contrast;
    if (document.activeElement !== $('gam')) $('gam').value = s.gamma;
    $('vSat').textContent = Math.round(s.saturation) + '%';
    $('vVib').textContent = Math.round(s.vibrance);
    $('vHue').textContent = Math.round(s.hue) + '\u00b0';
    $('vCon').textContent = Math.round(s.contrast) + '%';
    $('vGam').textContent = Number(s.gamma).toFixed(2);

    if (s.presets && $('preset').options.length !== s.presets.length + 1) {
      $('preset').innerHTML = '<option value="">Presets\u2026</option>';
      s.presets.forEach(function (name) {
        var option = document.createElement('option');
        option.value = name; option.textContent = name;
        $('preset').appendChild(option);
      });
    }
  }

  function send(payload) {
    if (socket && socket.readyState === 1) socket.send(JSON.stringify(payload));
  }

  function connect() {
    var proto = location.protocol === 'https:' ? 'wss://' : 'ws://';
    socket = new WebSocket(proto + location.host + '/ws?t=' + encodeURIComponent(token));

    socket.onopen = function () {
      status.textContent = 'Connected';
      status.className = 'on';
    };
    socket.onclose = function () {
      status.textContent = 'Disconnected \u2014 retrying';
      status.className = 'off';
      setTimeout(connect, 2000);
    };
    socket.onerror = function () { status.textContent = 'Connection error'; status.className = 'off'; };
    socket.onmessage = function (event) {
      try { paint(JSON.parse(event.data)); } catch (e) { }
    };
  }

  ['sat','vib','hue','con','gam'].forEach(function (id) {
    $(id).addEventListener('input', function () {
      var payload = { type: 'set' };
      payload.saturation = Number($('sat').value);
      payload.vibrance = Number($('vib').value);
      payload.hue = Number($('hue').value);
      payload.contrast = Number($('con').value);
      payload.gamma = Number($('gam').value);
      $('vSat').textContent = payload.saturation + '%';
      $('vVib').textContent = payload.vibrance;
      $('vHue').textContent = payload.hue + '\u00b0';
      $('vCon').textContent = payload.contrast + '%';
      $('vGam').textContent = payload.gamma.toFixed(2);
      send(payload);
    });
  });

  $('preset').addEventListener('change', function () {
    if (this.value) { send({ type: 'preset', preset: this.value }); }
  });

  $('reset').addEventListener('click', function () { send({ type: 'reset' }); });

  connect();
})();
</script>
</body>
</html>
""";
}
