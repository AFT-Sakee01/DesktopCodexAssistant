using System;
using System.Drawing;
using System.Windows.Forms;
using System.Threading.Tasks;

internal sealed partial class CaptionsBoardForm
{
    private ContextMenuStrip operationsMenu;
    private bool OperationsMenuOpen {get{return operationsMenu!=null&&operationsMenu.Visible;}}
    private ToolStripMenuItem RemoteItem(string label,string command,string value=null,bool selected=false)
    {
        var item=new ToolStripMenuItem(label){Checked=selected,Name=command+":"+(value??"")};
        item.Click+=(s,e)=>RunBridgeOperation(command,value);return item;
    }
    private ContextMenuStrip BuildOperationsMenu(BridgeSnapshot current)
    {
        var menu=new ContextMenuStrip{ShowCheckMargin=true,BackColor=DesignTokens.Colors.AppBackground,ForeColor=DesignTokens.Colors.TextStrong,Renderer=new ToolStripProfessionalRenderer(new CaptionMenuColors())};
        menu.Items.Add(RemoteItem("新话题 · 保留文章","new_topic"));
        menu.Items.Add(RemoteItem(current!=null&&current.temporarily_hidden?"恢复两处字幕":"临时隐藏两处字幕","toggle_hidden"));
        menu.Items.Add(RemoteItem("打开完整文章 · 搜索 / 复制 / 导出","article"));
        var output=new ToolStripMenuItem("输出位置");string[] modes={"auto","standalone","dca","both"},labels={"自动 · DCA 优先","仅独立字幕","仅 DCA","两处同时显示"};
        for(int i=0;i<modes.Length;i++)output.DropDownItems.Add(RemoteItem(labels[i],"output_mode",modes[i],current!=null&&current.output_mode==modes[i]));menu.Items.Add(output);
        var contextMenu=new ToolStripMenuItem("翻译上下文");
        bool formatSupported=current!=null&&!string.IsNullOrEmpty(current.context_format);
        string[] formats={"source","translation","bilingual"},formatLabels={"仅原文（默认）","仅译文","原文＋译文"};
        for(int i=0;i<formats.Length;i++)
        {
            var item=RemoteItem(formatLabels[i],"context_format",formats[i],formatSupported&&current.context_format==formats[i]);
            item.Enabled=formatSupported;contextMenu.DropDownItems.Add(item);
        }
        var compress=RemoteItem("滚动上下文压缩（默认开启）","context_compression",current!=null&&!current.context_compression?"true":"false",current!=null&&current.context_compression);
        contextMenu.DropDownItems.Add(RemoteItem("自定义压缩参数…","settings_page","advanced"));
        compress.Enabled=current!=null&&current.context_compression_supported;contextMenu.DropDownItems.Add(compress);
        if(current!=null&&current.context_compression_supported&&current.context_compression)
            contextMenu.DropDownItems.Add(new ToolStripMenuItem("最近最多 "+(current.compression_recent_sentences>0?current.compression_recent_sentences:3)+" 句＋摘要 · "+current.context_compression_state){Enabled=false,Name="compression_state"});
        contextMenu.DropDownItems.Add(new ToolStripSeparator());
        contextMenu.DropDownItems.Add(new ToolStripMenuItem(ContextUsageLabel(current)){Enabled=false,Name="context_usage"});
        contextMenu.DropDownItems.Add(RemoteItem("上下文详细设置…","settings_page","advanced"));menu.Items.Add(contextMenu);
        var reading=new ToolStripMenuItem("独立字幕阅读样式");
        var recent=new ToolStripMenuItem("最近译文句数");for(int i=0;i<=5;i++)recent.DropDownItems.Add(RemoteItem(i+" 句","recent_sentences",i.ToString(),current!=null&&current.recent_sentences==i));reading.DropDownItems.Add(recent);
        var opacity=new ToolStripMenuItem("背景不透明度");foreach(int n in new[]{25,50,75,92,100})opacity.DropDownItems.Add(RemoteItem(n+"%","opacity_percent",n.ToString(),current!=null&&current.opacity_percent==n));reading.DropDownItems.Add(opacity);
        var monitor=new ToolStripMenuItem("显示器");monitor.DropDownItems.Add(RemoteItem("主显示器（自动）","monitor","",current!=null&&string.IsNullOrEmpty(current.monitor)));foreach(var screen in Screen.AllScreens)monitor.DropDownItems.Add(RemoteItem(screen.DeviceName,"monitor",screen.DeviceName,current!=null&&current.monitor==screen.DeviceName));reading.DropDownItems.Add(monitor);
        reading.DropDownItems.Add(RemoteItem("更多阅读设置…","settings_page","display"));menu.Items.Add(reading);
        var idle=new ToolStripMenuItem("两处字幕无新译文时隐藏");foreach(int seconds in new[]{0,5,15,30,60})idle.DropDownItems.Add(RemoteItem(seconds==0?"一直显示":seconds+" 秒","idle_hide_seconds",seconds.ToString(),current!=null&&current.idle_hide_seconds==seconds));menu.Items.Add(idle);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(RemoteItem("编辑个人术语表…","settings_page","glossary"));
        menu.Items.Add(RemoteItem("配置全局快捷键…","settings_page","shortcuts"));
        menu.Items.Add(RemoteItem("翻译设置…","settings"));
        var diagnostic=new ToolStripMenuItem("诊断与恢复");
        diagnostic.DropDownItems.Add(new ToolStripMenuItem(current==null?"翻译程序未连接":DiagnosticLabel(current)){Enabled=false});
        if(current!=null)
        {
            diagnostic.DropDownItems.Add(new ToolStripMenuItem("DCA 显示连接："+(current.dca_connected?"正常":"未就绪")){Enabled=false});
            if(!string.IsNullOrEmpty(current.shortcut_status))diagnostic.DropDownItems.Add(new ToolStripMenuItem(current.shortcut_status){Enabled=false});
        }
        diagnostic.DropDownItems.Add(RemoteItem("启动缺失依赖 / 重试翻译","retry"));
        diagnostic.DropDownItems.Add(RemoteItem("重新连接 Windows 字幕","reconnect_capture"));
        diagnostic.DropDownItems.Add(RemoteItem("打开详细诊断…","settings_page","advanced"));menu.Items.Add(diagnostic);
        // A menu can extend beyond the layered board. Keep it alive across dock hover/timeout and
        // consume its last click before resuming outside-click dismissal after it closes.
        menu.Closed+=(s,e)=>{ResetAutoHideClock();dockPointerLeftUtc=DateTime.MinValue;Point point;DateTime utc;OutsideClickDismissalMonitor.TryGetClickAfter(ref outsideClickSequence,out point,out utc);};
        StyleOperationItems(menu.Items,menu.Renderer);
        return menu;
    }
    private static void StyleOperationItems(ToolStripItemCollection items,ToolStripRenderer renderer)
    {
        foreach(ToolStripItem item in items)
        {
            item.ForeColor=DesignTokens.Colors.TextStrong;var parent=item as ToolStripMenuItem;
            if(parent!=null&&parent.HasDropDownItems){parent.DropDown.BackColor=DesignTokens.Colors.AppBackground;parent.DropDown.Renderer=renderer;StyleOperationItems(parent.DropDownItems,renderer);}
        }
    }
    private sealed class CaptionMenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground {get{return DesignTokens.Colors.AppBackground;}}
        public override Color ImageMarginGradientBegin {get{return DesignTokens.Colors.AppBackground;}}
        public override Color ImageMarginGradientMiddle {get{return DesignTokens.Colors.AppBackground;}}
        public override Color ImageMarginGradientEnd {get{return DesignTokens.Colors.AppBackground;}}
        public override Color MenuBorder {get{return DesignTokens.Colors.Border;}}
        public override Color MenuItemBorder {get{return DesignTokens.Colors.Border;}}
        public override Color MenuItemSelected {get{return Color.FromArgb(45,48,54);}}
        public override Color MenuItemSelectedGradientBegin {get{return MenuItemSelected;}}
        public override Color MenuItemSelectedGradientEnd {get{return MenuItemSelected;}}
    }
    private static string ContextUsageLabel(BridgeSnapshot s)
    {
        if(s==null)return "翻译程序未连接";
        if(!s.context_aware)return "上下文已关闭";
        if(string.IsNullOrEmpty(s.context_format))return "上限 "+s.context_pairs+" 句 · 当前翻译器版本尚不提供实际用量";
        if(!s.context_usage_known)return "上限 "+s.context_pairs+" 句 · 等待下一次翻译统计";
        return "上次带入 "+s.context_used+(s.context_summary_used?"＋摘要":"")+" / 可用 "+s.context_available+" 句 · 上限 "+s.context_pairs+(s.context_budget_limited?" · 长度预算截断":"");
    }
    private static string DiagnosticLabel(BridgeSnapshot s)
    {
        switch(s.diagnostic_code)
        {
            case "standby":return "待命 · 点击启动翻译";
            case "capture_stopped":return "Windows 实时字幕未运行";
            case "capture_unresolved":return "未读到字幕 · 检查音源与语言包";
            case "translation_pending":return "已收到原文 · 等待模型翻译";
            case "translation_failed":return "模型翻译失败 · 检查模型或重试";
            default:return string.IsNullOrEmpty(s.status)?"正在聆听":s.status;
        }
    }
    private void OpenOperationsMenu()
    {
        if(operationsMenu!=null)operationsMenu.Dispose();operationsMenu=BuildOperationsMenu(CaptionBridgeClient.Cached());operationsMenu.Show(Cursor.Position);
    }
    private void RunBridgeOperation(string command,string value)
    {
        if(operationRunning)return;var reader=ResolveReader();if(reader==null)return;
        operationRunning=true;pendingAction=CaptionsHitAction.TranslatorSettings;RenderLayeredWindow();
        Task.Run(()=>{string detail;bool ok=CaptionBridgeClient.Command(command,value,true,out detail);CompleteAsyncOperation(reader,ok,detail);});
    }
}
