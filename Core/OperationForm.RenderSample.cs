using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;

// Test-only render harness for --render-operation: paints the single retained RadialDial frame
// plus the Operation companion windows.
internal sealed partial class OperationForm
{
    internal static void RenderVariantSamples(string outputDir)
    {
        Directory.CreateDirectory(outputDir);
        OperationRenderVariant[] variants = { OperationRenderVariant.RadialDial };

        foreach (OperationRenderVariant variant in variants)
        {
            WidgetSettings settings = WidgetSettings.CreateDefaults();
            settings.OperationRenderVariant = variant;
            settings.Normalize();

            using (OperationForm form = new OperationForm(
                settings,
                () => { },
                () => { },
                () => { },
                (title, message, icon) => { },
                () => true,
                () => true,
                () => true,
                (enabled) => enabled,
                (enabled) => enabled,
                (propertyName, enabled, notify) => enabled))
            {
                form.SetRadialDialExpandedForSample(true);

                form.SetLayerScale(2.0f);
                form.MaximumSize = new Size(4000, 4000);
                form.SaveRadialSample(outputDir, "operation-" + variant.ToString().ToLowerInvariant(), DesignTokens.Colors.AppBackground);
                form.CurrentSettings.OperationSettingsLogicExtensionEnabled = true;
                form.SetLayerScale(1f);
                form.SaveRadialSample(outputDir, "operation-extended", Color.White);
                form.radialSelectionPathIds.Add("all_codex_quota_protection");
                form.SaveRadialSample(outputDir, "operation-quota-protection", Color.White);
            }
        }

        // The task board reads live Codex sessions, which a sample run must not depend on. Publish a
        // fixture snapshot for the board, then restore the real provider.
        Func<CodexTaskMonitorSnapshot> savedProvider = CodexTaskPresentation.SnapshotProvider;
        try
        {
            DateTime sampleNow = DateTime.Now;
            CodexTaskPresentation.SnapshotProvider = delegate
            {
                return CodexTaskPresentation.CreateFixtureSnapshot(sampleNow);
            };
            RenderEdgeDockTabSample(outputDir);
            CodexIqBoardForm.RenderSample(outputDir);
            ResetSpeedBoardForm.RenderSample(outputDir);
            SystemDayBoardForm.RenderSample(outputDir);
        }
        finally
        {
            CodexTaskPresentation.SnapshotProvider = savedProvider;
        }
    }

    private void SaveRadialSample(string outputDir, string name, Color background)
    {
        Size size = GetDesiredSize();
        using (Bitmap bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb))
        using (Graphics g = Graphics.FromImage(bitmap))
        {
            g.Clear(background);
            DrawOperationWindow(g);
            string path = Path.Combine(outputDir, name + ".png");
            bitmap.Save(path, ImageFormat.Png);
            Console.WriteLine(name + " -> " + path);
        }
    }

    // Current-mode sample: real settings.ini (button size/offsets/variant/transparency), drawn
    // through the real DrawOperationWindow pipeline and composited like the on-screen window.
    internal static void RenderCurrentSample(string outputDir)
    {
        WidgetSettings settings = WidgetSettings.Load();
        using (OperationForm form = new OperationForm(
            settings,
            () => { },
            () => { },
            () => { },
            (title, message, icon) => { },
            () => true,
            () => true,
            () => true,
            (enabled) => enabled,
            (enabled) => enabled,
            (propertyName, enabled, notify) => enabled))
        {
            form.SetRadialDialExpandedForSample(true);
            form.SetLayerScale(2.0f);
            form.MaximumSize = new Size(4000, 4000);
            form.Size = form.GetDesiredSize();
            RenderSampleSupport.SaveComposited(
                outputDir,
                "operation-current.png",
                form.Width,
                form.Height,
                255,
                form.DrawOperationWindow);
        }
    }
}
