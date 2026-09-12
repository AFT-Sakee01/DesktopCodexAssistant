using System;
using System.Threading;

// Cache-only public contract retained for the existing strip/article. All text arrives through the
// local protocol; no UI Automation, HTTP, external settings or SQLite work remains in this reader.
internal sealed class TranslatorCaptionReader
{
    internal const int RefreshIntervalMs=250;
    internal const int SettledHistoryLimit=WidgetSettings.MaxCaptionOverlaySettledLines;
    private readonly object stateLock=new object();
    private TranslatorCaptionSnapshot snapshot=TranslatorCaptionSnapshot.CreateEmpty();
    private readonly CaptionTranscript transcript=new CaptionTranscript();
    private string session="";
    private long lastSequence;
    private DateTime lastRefreshUtc;
    private int refreshing;
    // Written on the UI thread before each poll. Diagnostic readers leave heartbeat disabled so
    // rendering a sample never steals standalone output from a real user.
    internal bool SendDisplayHeartbeat;
    internal bool CanDisplay;
    internal CaptionTranscript Transcript {get{return transcript;}}
    internal TranslatorCaptionSnapshot GetSnapshot(){lock(stateLock)return snapshot.Clone();}
    internal void RefreshIfDue()
    {
        lock(stateLock){if(DateTime.UtcNow-lastRefreshUtc<TimeSpan.FromMilliseconds(RefreshIntervalMs))return;lastRefreshUtc=DateTime.UtcNow;}
        if(Interlocked.CompareExchange(ref refreshing,1,0)!=0)return;
        try
        {
            string currentSession;long after;lock(stateLock){currentSession=session;after=lastSequence;}
            var reply=CaptionBridgeClient.Request(new BridgeRequest{command=SendDisplayHeartbeat?"poll":"status",dca_can_display=CanDisplay,session=currentSession,after_seq=after});
            if(reply.ok)ApplyRemote(reply);else Disconnect();
        }
        catch{Disconnect();}
        finally{Interlocked.Exchange(ref refreshing,0);}
    }
    private void Disconnect(){lock(stateLock)snapshot=TranslatorCaptionSnapshot.CreateEmpty();}
    internal void ApplyRemote(BridgeSnapshot remote)
    {
        lock(stateLock)
        {
            if(remote.session!=session){session=remote.session;lastSequence=0;}
            if(remote.dca_output&&remote.entries!=null)foreach(var entry in remote.entries)
            {
                if(entry==null||entry.seq<=lastSequence)continue;
                DateTime utc;if(!DateTime.TryParse(entry.utc,out utc))utc=DateTime.UtcNow;
                transcript.Append(entry.translated,entry.original,utc.ToUniversalTime());lastSequence=entry.seq;
            }
            snapshot=new TranslatorCaptionSnapshot{TranslatorRunning=remote.running,CaptionElementsResolved=remote.resolved,
                OriginalCaption=remote.dca_output?(remote.original??""):"",TranslatedCaption=remote.dca_output?(remote.translated??""):"",
                SettledTranslations=remote.dca_output?(string[])(remote.settled??new string[0]).Clone():new string[0],UpdatedUtc=DateTime.UtcNow};
        }
    }
    internal static void RunBridgeSelfTest()
    {
        var reader=new TranslatorCaptionReader();var reply=new BridgeSnapshot{ok=true,session="test",running=true,resolved=true,dca_output=true,original="source",translated="translation",entries=new[]{new BridgeEntry{seq=1,original="old",translated="旧译文",utc=DateTime.UtcNow.ToString("o")}}};
        reader.ApplyRemote(reply);int revision=reader.Transcript.Revision;reader.ApplyRemote(reply);
        if(reader.Transcript.Revision!=revision||reader.GetSnapshot().TranslatedCaption!="translation")throw new InvalidOperationException("Caption reconnect dedup failed");
        reader.Disconnect();reader.ApplyRemote(reply);if(reader.Transcript.Revision!=revision)throw new InvalidOperationException("Reconnect replay failed");
        reply.dca_output=false;reader.ApplyRemote(reply);if(reader.GetSnapshot().HasText())throw new InvalidOperationException("Independent-only output leaked to DCA");
        reader.Transcript.Clear();reader.ApplyRemote(reply);if(reader.Transcript.BuildParagraphs(true).Count!=0)throw new InvalidOperationException("DCA clear replays old article");
    }
}
