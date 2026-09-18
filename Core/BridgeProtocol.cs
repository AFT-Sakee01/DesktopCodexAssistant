using System;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

// Canonical wire contract owned by DCA-Livetranslator. DCA carries an identical source copy;
// build/verification compares hashes. No dependency on either program's UI or settings types.
internal sealed class BridgeEntry
{
    public long record_id { get; set; }
    public string state { get; set; }
    public long seq { get; set; }
    public string original { get; set; }
    public string translated { get; set; }
    public string utc { get; set; }
}
internal sealed class BridgeRequest
{
    public int schema_version { get; set; }
    public string command { get; set; }
    public string value { get; set; }
    public string session { get; set; }
    public long after_seq { get; set; }
    public long after_article_seq { get; set; }
    public bool dca_can_display { get; set; }
    public string request_id { get; set; }
}
internal sealed class BridgeSnapshot
{
    public int schema_version { get; set; }
    public bool ok { get; set; }
    public string error { get; set; }
    public string session { get; set; }
    public bool running { get; set; }
    public bool resolved { get; set; }
    public bool geniex { get; set; }
    public bool live_captions { get; set; }
    public bool dca_output { get; set; }
    public bool standalone_output { get; set; }
    public bool display_hidden { get; set; }
    public bool temporarily_hidden { get; set; }
    public bool dca_connected { get; set; }
    public bool article_supported { get; set; }
    public BridgeEntry[] article_entries { get; set; }
    public long article_revision { get; set; }
    public string diagnostic_code { get; set; }
    public string shortcut_status { get; set; }
    public int recent_sentences { get; set; }
    public int opacity_percent { get; set; }
    public int idle_hide_seconds { get; set; }
    public string monitor { get; set; }
    public string status { get; set; }
    public string model { get; set; }
    public string[] models { get; set; }
    public bool context_aware { get; set; }
    public int context_pairs { get; set; }
    public string settings_json { get; set; }
    public int compression_recent_sentences { get; set; }
    public bool context_compression_supported { get; set; }
    public bool context_compression { get; set; }
    public bool context_summary_ready { get; set; }
    public bool context_summary_used { get; set; }
    public string context_compression_state { get; set; }
    // True only while a summary request is in flight. The state string above is prose for the
    // board; this is what the caption strip draws its summarizing hint from, so rewording that
    // string cannot silently turn the hint off.
    public bool context_compressing { get; set; }
    // stream / sentence / clause -- the translator's three-way translation-timing choice.
    public string sentence_mode { get; set; }
    // Additive, so an older translator simply leaves them null/false and the board shows Windows.
    // Recognized but not yet translated; empty once its translation is on screen.
    public string pending_source { get; set; }
    public string caption_source { get; set; }
    public bool caption_source_installed { get; set; }
    public int context_compressed_batches { get; set; }
    public string context_format { get; set; }
    public bool context_usage_known { get; set; }
    public int context_available { get; set; }
    public int context_used { get; set; }
    public bool context_budget_limited { get; set; }
    public string source_language { get; set; }
    public string target_language { get; set; }
    public string output_mode { get; set; }
    public string original { get; set; }
    public string translated { get; set; }
    public string[] settled { get; set; }
    public BridgeEntry[] entries { get; set; }
    public long last_seq { get; set; }
    public long first_seq { get; set; }
    public string last_success_utc { get; set; }
}
internal static class BridgeProtocol
{
    internal const int Version = 1;
    internal const int MaxBytes = 2 * 1024 * 1024;
    internal static string TestSuffix = "";
    internal static string PipeName { get { return "DCA-Livetranslator-v1-" + WindowsIdentity.GetCurrent().User.Value + TestSuffix; } }
    internal static JavaScriptSerializer Json() { return new JavaScriptSerializer { MaxJsonLength = MaxBytes, RecursionLimit = 32 }; }
    internal static void Write(Stream pipe, object value)
    {
        byte[] body = Encoding.UTF8.GetBytes(Json().Serialize(value));
        if (body.Length > MaxBytes) throw new InvalidDataException("Frame too large");
        byte[] size = BitConverter.GetBytes(body.Length);
        WritePart(pipe, size); WritePart(pipe, body);
    }
    private static void WritePart(Stream pipe, byte[] data)
    {
        Task task = pipe.WriteAsync(data, 0, data.Length);
        if (!task.Wait(1500)) { pipe.Dispose(); throw new TimeoutException("Pipe write deadline"); }
        task.GetAwaiter().GetResult();
    }
    internal static T Read<T>(Stream pipe)
    {
        int count = BitConverter.ToInt32(ReadExact(pipe, 4), 0);
        if (count < 1 || count > MaxBytes) throw new InvalidDataException("Invalid frame length");
        return Json().Deserialize<T>(new UTF8Encoding(false, true).GetString(ReadExact(pipe, count)));
    }
    private static byte[] ReadExact(Stream pipe, int count)
    {
        byte[] bytes = new byte[count]; int offset = 0;
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(1500);
        while (offset < count)
        {
            Task<int> task = pipe.ReadAsync(bytes, offset, count - offset);
            int wait = Math.Max(1, (int)(deadline - DateTime.UtcNow).TotalMilliseconds);
            if (!task.Wait(wait)) { pipe.Dispose(); throw new TimeoutException("Pipe read deadline"); }
            int got = task.GetAwaiter().GetResult();
            if (got == 0) throw new EndOfStreamException();
            offset += got;
        }
        return bytes;
    }
    internal static BridgeSnapshot Send(BridgeRequest request)
    {
        request.schema_version = Version;
        using (NamedPipeClientStream pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
        {
            pipe.Connect(350);
            Write(pipe, request);
            BridgeSnapshot reply = Read<BridgeSnapshot>(pipe);
            if (reply == null || reply.schema_version != Version) throw new InvalidDataException("Protocol version mismatch");
            return reply;
        }
    }
}
