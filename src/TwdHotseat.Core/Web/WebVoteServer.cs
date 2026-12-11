using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Web;
using TwdHotseat.Core.Models;

namespace TwdHotseat.Core.Web;

public sealed record WebVoteStatePayload(
    string VotePhase,
    string StatusMessage,
    string NextTieBreakerName,
    string? WinningLabel,
    IReadOnlyList<string> SlotLabels,
    IReadOnlyList<WebVoterDto> Voters);

public sealed record WebVoterDto(
    string VoterId,
    string DisplayName,
    bool IsWebVoter,
    bool HasVoted,
    string? RevealedChoice);

/// <summary>
/// Zero-Admin-privilege local HTTP server over TcpListener allowing mobile browsers on the same LAN
/// to join and participate in blind votes alongside physical controllers.
/// </summary>
public sealed class WebVoteServer : IDisposable
{
    private sealed record VoteRequestDto(string? VoterId, string? VoterName, int Choice);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly Func<WebVoteStatePayload> _getState;
    private readonly Action<string, string> _onRegisterVoter;
    private readonly Action<string, string, VoteChoice> _onVoteSubmitted;

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;

    public int BoundPort { get; private set; }
    public bool IsRunning => _listener is not null;

    public WebVoteServer(
        Func<WebVoteStatePayload> getState,
        Action<string, string> onRegisterVoter,
        Action<string, string, VoteChoice> onVoteSubmitted)
    {
        _getState = getState;
        _onRegisterVoter = onRegisterVoter;
        _onVoteSubmitted = onVoteSubmitted;
    }

    public void Start(int port)
    {
        Stop();
        _listener = new TcpListener(IPAddress.Any, port);
        _listener.Start();
        BoundPort = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _cts = new CancellationTokenSource();
        _acceptTask = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    public void Stop()
    {
        if (_listener is null) return;
        try { _cts?.Cancel(); } catch { }
        try { _listener.Stop(); } catch { }
        try { _acceptTask?.Wait(400); } catch { }
        _cts?.Dispose();
        _cts = null;
        _listener = null;
        BoundPort = 0;
    }

    public static List<string> GetLanUrls(int port)
    {
        var urls = new List<string>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork &&
                        !IPAddress.IsLoopback(ua.Address))
                    {
                        urls.Add($"http://{ua.Address}:{port}");
                    }
                }
            }
        }
        catch
        {
            // Ignore network enumeration issues
        }

        if (urls.Count == 0)
            urls.Add($"http://127.0.0.1:{port}");

        return urls;
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is not null)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(ct);
                _ = Task.Run(() => HandleClientAsync(client, ct), ct);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch { }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            client.ReceiveTimeout = 3000;
            client.SendTimeout = 3000;
            using var stream = client.GetStream();

            var rawBuffer = new byte[16384];
            int totalRead = 0;
            int headerEnd = -1;

            while (totalRead < rawBuffer.Length)
            {
                int read = await stream.ReadAsync(rawBuffer.AsMemory(totalRead), ct);
                if (read == 0) break;
                totalRead += read;
                headerEnd = FindHeaderEnd(rawBuffer, totalRead);
                if (headerEnd >= 0) break;
            }

            if (headerEnd < 0) return;

            string headerText = Encoding.UTF8.GetString(rawBuffer, 0, headerEnd);
            var lines = headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length == 0) return;

            var reqParts = lines[0].Split(' ');
            if (reqParts.Length < 2) return;

            string method = reqParts[0].ToUpperInvariant();
            string rawTarget = reqParts[1];
            int queryIdx = rawTarget.IndexOf('?');
            string path = queryIdx >= 0 ? rawTarget[..queryIdx] : rawTarget;
            string query = queryIdx >= 0 ? rawTarget[(queryIdx + 1)..] : string.Empty;

            int contentLength = 0;
            bool isChunked = false;
            bool expectContinue = false;
            foreach (var line in lines.Skip(1))
            {
                int colon = line.IndexOf(':');
                if (colon <= 0) continue;
                string key = line[..colon].Trim();
                string val = line[(colon + 1)..].Trim();

                if (key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(val, out int len))
                {
                    contentLength = Math.Clamp(len, 0, 16384);
                }
                else if (key.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) &&
                         val.Contains("chunked", StringComparison.OrdinalIgnoreCase))
                {
                    isChunked = true;
                }
                else if (key.Equals("Expect", StringComparison.OrdinalIgnoreCase) &&
                         val.Contains("100-continue", StringComparison.OrdinalIgnoreCase))
                {
                    expectContinue = true;
                }
            }

            if (expectContinue)
            {
                byte[] cont = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                await stream.WriteAsync(cont, ct);
                await stream.FlushAsync(ct);
            }

            int bodyStart = headerEnd + 4;
            int alreadyHaveBody = Math.Max(0, totalRead - bodyStart);

            if (method == "GET" && path == "/")
            {
                await WriteResponseAsync(stream, "200 OK", "text/html; charset=utf-8", MobileHtml, ct);
                return;
            }

            if (method == "GET" && path == "/api/state")
            {
                var qParams = HttpUtility.ParseQueryString(query);
                string? voterId = qParams["voterId"];
                string? voterName = qParams["name"];
                if (!string.IsNullOrWhiteSpace(voterId))
                {
                    _onRegisterVoter(voterId, voterName ?? "手机玩家");
                }

                string json = JsonSerializer.Serialize(_getState(), JsonOptions);
                await WriteResponseAsync(stream, "200 OK", "application/json; charset=utf-8", json, ct);
                return;
            }

            if (method == "POST" && path == "/api/vote")
            {
                try
                {
                    string bodyStr = isChunked
                        ? await ReadChunkedBodyAsync(stream, rawBuffer, bodyStart, alreadyHaveBody, ct)
                        : await ReadFixedBodyAsync(stream, rawBuffer, bodyStart, alreadyHaveBody, contentLength, ct);

                    var req = JsonSerializer.Deserialize<VoteRequestDto>(bodyStr, JsonOptions);
                    if (req is null || string.IsNullOrWhiteSpace(req.VoterId) || req.Choice is < 0 or > 3)
                    {
                        await WriteResponseAsync(stream, "400 Bad Request", "application/json; charset=utf-8", "{\"ok\":false}", ct);
                        return;
                    }

                    _onVoteSubmitted(req.VoterId, req.VoterName ?? "手机玩家", (VoteChoice)req.Choice);
                    await WriteResponseAsync(stream, "200 OK", "application/json; charset=utf-8", "{\"ok\":true}", ct);
                    return;
                }
                catch
                {
                    await WriteResponseAsync(stream, "400 Bad Request", "application/json; charset=utf-8", "{\"ok\":false}", ct);
                    return;
                }
            }

            await WriteResponseAsync(stream, "404 Not Found", "text/plain; charset=utf-8", "Not Found", ct);
        }
    }

    private static async Task<string> ReadFixedBodyAsync(
        NetworkStream stream,
        byte[] initialBuffer,
        int bodyStart,
        int alreadyHaveBody,
        int contentLength,
        CancellationToken ct)
    {
        if (contentLength <= 0) return string.Empty;
        var bodyBytes = new byte[contentLength];
        int copyLen = Math.Min(alreadyHaveBody, contentLength);
        Array.Copy(initialBuffer, bodyStart, bodyBytes, 0, copyLen);
        int offset = copyLen;
        while (offset < contentLength)
        {
            int read = await stream.ReadAsync(bodyBytes.AsMemory(offset, contentLength - offset), ct);
            if (read == 0) break;
            offset += read;
        }
        return Encoding.UTF8.GetString(bodyBytes, 0, offset);
    }

    private static async Task<string> ReadChunkedBodyAsync(
        NetworkStream stream,
        byte[] initialBuffer,
        int bodyStart,
        int alreadyHaveBody,
        CancellationToken ct)
    {
        using var accumulated = new MemoryStream();
        if (alreadyHaveBody > 0)
            accumulated.Write(initialBuffer, bodyStart, alreadyHaveBody);

        var scratch = new byte[4096];
        while (true)
        {
            var data = accumulated.ToArray();
            if (TryDecodeChunked(data, out string decoded))
                return decoded;

            int read = await stream.ReadAsync(scratch, ct);
            if (read == 0) break;
            accumulated.Write(scratch, 0, read);
            if (accumulated.Length > 32768) break;
        }

        TryDecodeChunked(accumulated.ToArray(), out string fallback);
        return fallback;
    }

    private static bool TryDecodeChunked(byte[] raw, out string decoded)
    {
        decoded = string.Empty;
        using var output = new MemoryStream();
        int pos = 0;

        while (pos < raw.Length)
        {
            int lineEnd = FindCrlf(raw, pos);
            if (lineEnd < 0) return false;

            string sizeHex = Encoding.ASCII.GetString(raw, pos, lineEnd - pos).Split(';')[0].Trim();
            if (!int.TryParse(sizeHex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int chunkSize))
                return false;

            pos = lineEnd + 2;
            if (chunkSize == 0)
            {
                decoded = Encoding.UTF8.GetString(output.ToArray());
                return true;
            }

            if (pos + chunkSize + 2 > raw.Length)
                return false;

            output.Write(raw, pos, chunkSize);
            pos += chunkSize + 2; // Skip chunk data and trailing CRLF
        }

        return false;
    }

    private static int FindCrlf(byte[] buffer, int start)
    {
        for (int i = start; i <= buffer.Length - 2; i++)
        {
            if (buffer[i] == '\r' && buffer[i + 1] == '\n')
                return i;
        }
        return -1;
    }

    private static int FindHeaderEnd(byte[] buffer, int length)
    {
        for (int i = 0; i <= length - 4; i++)
        {
            if (buffer[i] == '\r' && buffer[i + 1] == '\n' && buffer[i + 2] == '\r' && buffer[i + 3] == '\n')
                return i;
        }
        return -1;
    }

    private static async Task WriteResponseAsync(NetworkStream stream, string status, string contentType, string body, CancellationToken ct)
    {
        byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
        string header = $"HTTP/1.1 {status}\r\n" +
                        $"Content-Type: {contentType}\r\n" +
                        $"Content-Length: {bodyBytes.Length}\r\n" +
                        "Cache-Control: no-store\r\n" +
                        "Connection: close\r\n\r\n";
        byte[] headerBytes = Encoding.UTF8.GetBytes(header);
        await stream.WriteAsync(headerBytes, ct);
        await stream.WriteAsync(bodyBytes, ct);
        await stream.FlushAsync(ct);
    }

    public void Dispose() => Stop();

    private const string MobileHtml = """
<!doctype html>
<html lang="zh-CN">
<head>
  <meta charset="utf-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1, maximum-scale=1" />
  <title>多人热座手机投票</title>
  <style>
    body { margin: 0; font-family: -apple-system, "Microsoft YaHei", sans-serif; background: #14171f; color: #eef2ff; padding: 16px; }
    .card { background: #1e2330; border: 1px solid #303a52; border-radius: 14px; padding: 14px; margin-bottom: 14px; }
    h1 { font-size: 18px; margin: 0 0 8px; color: #7cd4ff; }
    .row { display: flex; gap: 8px; align-items: center; }
    input { flex: 1; background: #11141c; color: #fff; border: 1px solid #3b4663; border-radius: 8px; padding: 10px; font-size: 15px; }
    .status { font-size: 16px; font-weight: 700; color: #ffd166; margin: 6px 0; }
    .sub { font-size: 13px; color: #a8b4cf; }
    .grid { display: grid; grid-template-columns: 1fr 1fr; gap: 12px; margin-top: 10px; }
    button.choice { border: none; border-radius: 12px; padding: 22px 10px; font-size: 17px; font-weight: 700; color: #fff; cursor: pointer; }
    button.choice:disabled { opacity: 0.35; cursor: not-allowed; }
    .c0 { background: #b48a1e; } .c1 { background: #2d6fb8; } .c2 { background: #2c8f58; } .c3 { background: #b53d47; }
    .chips { display: flex; flex-wrap: wrap; gap: 8px; margin-top: 8px; }
    .chip { background: #283044; border-radius: 999px; padding: 5px 10px; font-size: 13px; }
    .chip.done { background: #1f4f38; color: #9effbf; }
  </style>
</head>
<body>
  <div class="card">
    <h1>热座多人盲投 (手机端)</h1>
    <div class="row">
      <input id="nameInput" maxlength="14" placeholder="输入你的昵称" />
    </div>
    <div class="sub" id="tieInfo" style="margin-top:8px;">连接中...</div>
  </div>
  <div class="card">
    <div class="status" id="statusText">等待房主发起投票...</div>
    <div class="grid" id="btnGrid"></div>
  </div>
  <div class="card">
    <div class="sub">当前参与者状态</div>
    <div class="chips" id="voters"></div>
  </div>
<script>
  const voterKey = 'twd_hotseat_voter_id';
  const nameKey = 'twd_hotseat_voter_name';
  let voterId = localStorage.getItem(voterKey);
  if (!voterId) {
    voterId = 'web-' + Math.random().toString(16).slice(2, 10);
    localStorage.setItem(voterKey, voterId);
  }
  const nameInput = document.getElementById('nameInput');
  nameInput.value = localStorage.getItem(nameKey) || ('手机玩家-' + voterId.slice(-3));
  nameInput.addEventListener('change', () => localStorage.setItem(nameKey, nameInput.value.trim() || '手机玩家'));

  let localVotedThisRound = false;
  let lastPhase = '';

  async function sendVote(idx) {
    if (localVotedThisRound) return;
    localVotedThisRound = true;
    await fetch('/api/vote', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ voterId, voterName: nameInput.value.trim() || '手机玩家', choice: idx })
    });
    await poll();
  }

  async function poll() {
    try {
      const name = encodeURIComponent(nameInput.value.trim() || '手机玩家');
      const res = await fetch(`/api/state?voterId=${encodeURIComponent(voterId)}&name=${name}`);
      const data = await res.json();
      if (data.votePhase !== lastPhase) {
        if (data.votePhase === 'Voting') localVotedThisRound = false;
        lastPhase = data.votePhase;
      }
      document.getElementById('statusText').textContent = data.statusMessage;
      document.getElementById('tieInfo').textContent = `平票拍板顺位: ${data.nextTieBreakerName}`;

      const me = data.voters.find(v => v.voterId === voterId);
      const canVote = data.votePhase === 'Voting' && !(me && me.hasVoted) && !localVotedThisRound;

      const grid = document.getElementById('btnGrid');
      grid.innerHTML = '';
      data.slotLabels.forEach((lbl, idx) => {
        const b = document.createElement('button');
        b.className = `choice c${idx}`;
        b.textContent = lbl;
        b.disabled = !canVote;
        b.onclick = () => sendVote(idx);
        grid.appendChild(b);
      });

      const chips = document.getElementById('voters');
      chips.innerHTML = '';
      data.voters.forEach(v => {
        const span = document.createElement('span');
        span.className = 'chip' + (v.hasVoted ? ' done' : '');
        const tag = v.isWebVoter ? '📱' : '🎮';
        let state = v.hasVoted ? (v.revealedChoice ? `选了 ${v.revealedChoice}` : '已投 ✓') : '思考中';
        if (data.votePhase !== 'Voting' && data.votePhase !== 'Revealing' && !v.revealedChoice) state = '待机';
        span.textContent = `${tag} ${v.displayName}: ${state}`;
        chips.appendChild(span);
      });
    } catch (e) {}
  }
  poll();
  setInterval(poll, 550);
</script>
</body>
</html>
""";
}
