using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal static class AntigravityQuotaSelfTest
{
    internal static AntigravityQuotaSnapshot Sample()
    {
        DateTime now = DateTime.UtcNow;
        AntigravityQuotaSnapshot snapshot = new AntigravityQuotaSnapshot { Connected = true, CheckedAtUtc = now, ErrorCode = string.Empty };
        snapshot.Gemini.FiveHour = new AntigravityQuotaWindow { RemainingPercent = 84.5, ResetUtc = now.AddHours(3) };
        snapshot.Gemini.Weekly = new AntigravityQuotaWindow { RemainingPercent = 67.2, ResetUtc = now.AddDays(4) };
        snapshot.ClaudeGpt.FiveHour = new AntigravityQuotaWindow { RemainingPercent = 62.6, ResetUtc = now.AddHours(2) };
        snapshot.ClaudeGpt.Weekly = new AntigravityQuotaWindow { RemainingPercent = 87.5, ResetUtc = now.AddDays(6) };
        return snapshot;
    }

    internal static void Run()
    {
        TestPostTransport(false, false);
        TestPostTransport(true, false);
        TestPostTransport(false, true);
        using (CancellationTokenSource cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel();
            Check(AntigravityQuotaReader.Read(cancelled.Token).ErrorCode == "CANCELLED", "cancelled owner must not discover or request");
        }
        DateTime now = DateTime.UtcNow;
        string reset = now.AddHours(2).ToString("O", CultureInfo.InvariantCulture);
        string a = "{\"bucketId\":\"gemini-5h\",\"window\":\"5h\",\"remainingFraction\":0.23,\"resetTime\":\"" + reset + "\"}";
        string b = "{\"bucketId\":\"gemini-weekly\",\"window\":\"weekly\",\"remainingFraction\":0.79}";
        string json = "{\"response\":{\"groups\":[{\"buckets\":[" + b + "," + a + "]}]}}";
        AntigravityQuotaSnapshot parsed = AntigravityQuotaReader.Parse(json, now);
        Check(parsed.Connected && parsed.Gemini.FiveHour.RemainingPercent == 23 && parsed.Gemini.Weekly.RemainingPercent == 79,
            "bucket identity must win over source array order");
        Check(parsed.Gemini.FiveHour.ResetUtc == DateTime.Parse(reset, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind), "reset UTC preserved");
        Check(!parsed.ClaudeGpt.FiveHour.RemainingPercent.HasValue && !parsed.Gemini.Weekly.ResetUtc.HasValue, "missing fields stay unknown");
        Check(AntigravityQuotaReader.Parse(json.Replace("0.23", "0"), now).Gemini.FiveHour.RemainingPercent == 0, "zero is real exhaustion");
        Check(!AntigravityQuotaReader.Parse(json.Replace("0.23", "null"), now).Gemini.FiveHour.RemainingPercent.HasValue, "null is not exhaustion");
        Check(!AntigravityQuotaReader.Parse(json.Replace("0.23", "1.5"), now).Gemini.FiveHour.RemainingPercent.HasValue, "out of range rejected");
        Check(!AntigravityQuotaReader.Parse(json.Replace(b, a), now).Connected, "duplicate bucket rejected");
        Check(!AntigravityQuotaReader.Parse("{\"models\":{}}", now).Connected, "availability-only response is not quota");
        Check(!AntigravityQuotaReader.Parse("invalid", now).Connected, "malformed response rejected");
        AntigravityQuotaSnapshot clone = parsed.Clone(); clone.Gemini.FiveHour.RemainingPercent = 1;
        Check(parsed.Gemini.FiveHour.RemainingPercent == 23, "clone cannot mutate published state");
        MetricTileFeed feed = new MetricTileFeed { AntigravityQuota = parsed };
        MetricTileData tile = MetricTileModel.BuildTile(MetricTileId.AntigravityGeminiQuota, feed);
        Check(tile.OuterPercent == 79 && tile.InnerPercent == 23 && tile.CenterValue == "79", "weekly outer / five-hour inner");
        MetricTileData unknown = MetricTileModel.BuildTile(MetricTileId.AntigravityClaudeGptQuota, feed);
        Check(unknown.OuterPercent == -1 && unknown.InnerPercent == -1 && unknown.CenterValue == "--", "independent missing pool");
        string payload = new JavaScriptSerializer().Serialize(parsed.ToPayload());
        Check(payload.Contains("\"claude_gpt\"") && payload.Contains("\"known\":false") && !payload.Contains("csrf") && !payload.Contains("account"), "CLI privacy and null semantics");
        string shared = AiBalanceShareProtocol.Serialize(new AiBalanceShareSnapshot { GeneratedAtUtc = now, Antigravity = parsed });
        Check(shared.Contains("\"antigravity\"") && shared.Contains("\"codex\"") && shared.Contains("\"deepseek\""), "additive balance protocol");

        string path = Path.Combine(Path.GetTempPath(), "dca-antigravity-settings-" + Guid.NewGuid().ToString("N") + ".ini");
        try
        {
            File.WriteAllLines(path, new string[] { "Version=109", "UnifiedColumnSpacingEnabled=False", "RightTileAutoArrangeEnabled=False",
                "RightTileButtonOrder=ClaudeQuota,Cpu,CodexQuota,Memory,Disk,Network,Gpu,Npu,Power,Guard,DeepSeekQuota",
                "MetricTileLeftX=41,42,43,44,45,46,47,48,49,50,51", "MetricTileBottomY=81,82,83,84,85,86,87,88,89,90,91" }, SharedEncoding.Utf8NoBom);
            WidgetSettings settings = (WidgetSettings)typeof(WidgetSettings).GetMethod("LoadFromPath", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).Invoke(null, new object[] { path, false });
            Check(settings.MetricTileLeftX.Length == 13 && settings.MetricTileLeftX[10] == 51 && settings.MetricTileBottomY[10] == 91,
                "preserve eleven existing coordinates");
            Check(settings.MetricTileLeftX[11] == WidgetSettings.AutoTilePosition && settings.MetricTileBottomY[12] == WidgetSettings.AutoTilePosition,
                "append automatic positions");
            Check(settings.RightTileButtonOrder[0] == "ClaudeQuota" && settings.RightTileButtonOrder[11] == "AntigravityGeminiQuota" &&
                settings.RightTileButtonOrder[12] == "AntigravityClaudeGptQuota", "preserve custom order and append identities");
            typeof(WidgetSettings).GetMethod("SaveToPath", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(settings, new object[] { path, true });
            WidgetSettings roundtrip = (WidgetSettings)typeof(WidgetSettings).GetMethod("LoadFromPath", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).Invoke(null, new object[] { path, false });
            Check(roundtrip.RightTileButtonOrder.Length == 13 && roundtrip.MetricTileLeftX[10] == 51, "settings roundtrip");
        }
        finally { if (File.Exists(path)) File.Delete(path); }
        Console.WriteLine("Antigravity quota: PASS bounded POST/deadline/cancel, parser, partial/zero/invalid windows, clone, rings, CLI and 11-to-13 migration");
    }

    private static void TestPostTransport(bool oversized, bool stall)
    {
        TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        bool receivedBody = false;
        Task server = Task.Run((Action)delegate
        {
            try
            {
                using (TcpClient client = listener.AcceptTcpClient())
                using (NetworkStream stream = client.GetStream())
                {
                    stream.ReadTimeout = 2000;
                    StringBuilder headers = new StringBuilder();
                    while (headers.Length < 4096 && !headers.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
                    {
                        int next = stream.ReadByte(); if (next < 0) break; headers.Append((char)next);
                    }
                    receivedBody = headers.ToString().StartsWith("POST /quota ", StringComparison.Ordinal) &&
                        stream.ReadByte() == '{' && stream.ReadByte() == '}';
                    if (stall) { Thread.Sleep(350); return; }
                    string body = oversized ? new string('x', 80) : "{}";
                    byte[] response = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n" + body);
                    stream.Write(response, 0, response.Length);
                }
            }
            catch (IOException) { }
            catch (SocketException) { }
        });
        try
        {
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + port + "/quota");
            request.Method = "POST"; request.Proxy = null; request.AllowAutoRedirect = false;
            request.ServicePoint.Expect100Continue = false;
            BoundedHttpTextResult result = BoundedHttpTextReader.Execute(request, 16, stall ? 150 : 2000,
                CancellationToken.None, Encoding.ASCII.GetBytes("{}"));
            Check(server.Wait(3000), "test transport completion");
            Check(receivedBody, "POST writes body after configuring request");
            Check(stall ? !result.Success && result.ErrorCode == "BODY_DEADLINE" :
                oversized ? !result.Success && result.ErrorCode == "BODY_TOO_LARGE" : result.Success && result.Content == "{}", "bounded POST result");
        }
        finally { listener.Stop(); }
    }

    private static void Check(bool passed, string message)
    { if (!passed) throw new InvalidOperationException("Antigravity: " + message); }
}
