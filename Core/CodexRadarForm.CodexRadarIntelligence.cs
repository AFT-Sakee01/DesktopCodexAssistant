using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

internal sealed partial class CodexRadarForm
{
    private const string CodexRadarIntelligenceMetricsUrl =
        "https://codexradar.com/data/codex-four-task-summary.json";
    private const string CodexRadarFourTaskProtocol = "codex-four-weighted-150-v2";
    private const string CodexRadarInsightsUrl =
        "https://api.codexradar.com/api/v1/radar-insights";
    private const string CodexRadarArithmeticRecommendationMode =
        "comprehensive_arithmetic_mean";
    private const string CodexRadarWeightedRecommendationMode =
        "comprehensive_weighted_mean";

    private static bool TryReadCodexRadarIntelligenceStatus(
        string modelKey,
        out CodexRadarSnapshot snapshot,
        out ServiceHealthState health,
        out CodexRadarModelCatalogUpdate catalogUpdate,
        CancellationToken cancellationToken,
        out string failureCode)
    {
        failureCode = "HTTP";
        snapshot = null;
        catalogUpdate = null;
        string metricsContent;
        if (!TryReadCodexRadarUrlText(
                AddCacheBuster(CodexRadarIntelligenceMetricsUrl),
                "application/json,text/plain,*/*",
                out metricsContent,
                out health,
                cancellationToken))
        {
            return false;
        }

        if (!TryParseCodexRadarIntelligenceStatus(
                metricsContent,
                string.Empty,
                modelKey,
                true,
                out snapshot,
                out catalogUpdate))
        {
            health = ServiceHealthState.Unavailable;
            failureCode = "SCHEMA";
            return false;
        }

        failureCode = null;
        health = GetCodexRadarSnapshotHealth(snapshot);
        return true;
    }

    private static bool TryParseCodexRadarIntelligenceStatus(
        string metricsContent,
        string insightsContent,
        string modelKey,
        bool persistCatalog,
        out CodexRadarSnapshot snapshot,
        out CodexRadarModelCatalogUpdate catalogUpdate)
    {
        snapshot = null;
        catalogUpdate = null;
        if (string.IsNullOrWhiteSpace(metricsContent))
        {
            return false;
        }

        try
        {
            JavaScriptSerializer serializer = BoundedHttpTextReader.CreateJsonSerializer(
                BoundedHttpTextReader.PublicJsonMaxBytes);
            Dictionary<string, object> metricsRoot =
                serializer.DeserializeObject(metricsContent) as Dictionary<string, object>;
            if (metricsRoot != null && metricsRoot.ContainsKey("protocol"))
            {
                return TryParseCodexRadarFourTaskStatus(
                    metricsRoot, modelKey, persistCatalog, out snapshot, out catalogUpdate);
            }
            Dictionary<string, object> insightsRoot = null;
            if (!string.IsNullOrWhiteSpace(insightsContent))
            {
                try
                {
                    insightsRoot =
                        serializer.DeserializeObject(insightsContent) as Dictionary<string, object>;
                }
                catch
                {
                    // The optional scenario feed is not an IQ dependency. Treat an independently
                    // deployed or temporarily malformed response like an unavailable side feed.
                    insightsRoot = null;
                }
            }
            if (!HasCodexRadarIntelligenceSchema(metricsRoot, 3))
            {
                return false;
            }

            List<Dictionary<string, object>> metricPoints =
                GetQuotaObjectsFromArray(metricsRoot, "points");
            List<Dictionary<string, object>> comprehensivePoints =
                GetQuotaObjectsFromArray(insightsRoot, "comprehensive_points");
            if (metricPoints.Count == 0)
            {
                return false;
            }

            Dictionary<string, Dictionary<string, object>> metricsByKey =
                new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < metricPoints.Count; i++)
            {
                Dictionary<string, object> metric = metricPoints[i];
                if (!IsCodexRadarCodexIntelligencePoint(metric))
                {
                    continue;
                }

                string key = GetCodexRadarIntelligencePointKey(metric);
                if (key.Length == 0 || metricsByKey.ContainsKey(key))
                {
                    return false;
                }

                metricsByKey[key] = metric;
            }

            if (metricsByKey.Count == 0)
            {
                return false;
            }

            DateTime sourceUpdatedLocal;
            if (!TryGetCodexRadarIntelligenceSourceTime(metricsRoot, out sourceUpdatedLocal) &&
                !TryGetCodexRadarIntelligenceSourceTime(insightsRoot, out sourceUpdatedLocal))
            {
                return false;
            }

            List<KeyValuePair<string, Dictionary<string, object>>> combined =
                new List<KeyValuePair<string, Dictionary<string, object>>>();
            bool hasDeclaredComprehensivePoints = comprehensivePoints.Count > 0;
            if (hasDeclaredComprehensivePoints &&
                (!HasCodexRadarIntelligenceSchema(insightsRoot, 1) ||
                 !IsSupportedCodexRadarRecommendationMode(insightsRoot)))
            {
                // A payload that still declares the legacy aggregate must keep its reviewed
                // algorithm contract. Unknown aggregation semantics are not interchangeable.
                return false;
            }

            bool hasLegacyComprehensivePoints = hasDeclaredComprehensivePoints;
            if (hasLegacyComprehensivePoints)
            {
                HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < comprehensivePoints.Count; i++)
                {
                    Dictionary<string, object> comprehensive = comprehensivePoints[i];
                    string key = GetCodexRadarIntelligencePointKey(comprehensive);
                    Dictionary<string, object> metric;
                    if (key.Length == 0 || seen.Contains(key) ||
                        !metricsByKey.TryGetValue(key, out metric))
                    {
                        return false;
                    }

                    Dictionary<string, object> node = BuildCodexRadarIntelligenceModelNode(
                        comprehensive,
                        metric,
                        sourceUpdatedLocal);
                    if (node == null)
                    {
                        return false;
                    }

                    seen.Add(key);
                    combined.Add(new KeyValuePair<string, Dictionary<string, object>>(key, node));
                }

                if (combined.Count != comprehensivePoints.Count)
                {
                    return false;
                }
            }
            else
            {
                // Current RadarBench v1 publishes the displayed IQ in points[].iq. Keep the old
                // comprehensive-points adapter above for compatibility, but do not let the now
                // unrelated scenario-insights payload block this authoritative benchmark feed.
                for (int i = 0; i < metricPoints.Count; i++)
                {
                    Dictionary<string, object> metric = metricPoints[i];
                    if (!IsCodexRadarCodexIntelligencePoint(metric))
                    {
                        continue;
                    }

                    string key = GetCodexRadarIntelligencePointKey(metric);
                    Dictionary<string, object> node = BuildCodexRadarIntelligenceModelNode(
                        metric,
                        metric,
                        sourceUpdatedLocal);
                    if (key.Length == 0 || node == null)
                    {
                        return false;
                    }

                    combined.Add(new KeyValuePair<string, Dictionary<string, object>>(key, node));
                }
            }

            if (combined.Count == 0)
            {
                return false;
            }

            Dictionary<string, object> modelIq = BuildCodexRadarIntelligenceModelIqRoot(combined);
            Dictionary<string, object> selected = SelectCodexModelIqRoot(modelIq, modelKey);
            CodexRadarSnapshot candidate = CodexRadarSnapshot.CreateDefault();
            candidate.FetchedAtLocal = DateTime.Now;
            candidate.FetchedAtKnown = true;
            candidate.CheckedAtLocal = sourceUpdatedLocal;
            candidate.CheckedAtKnown = true;
            candidate.CodexIqModels = ExtractCodexIqBoardModels(modelIq, modelKey);
            if (!TryApplyCodexModelIqStatus(selected, candidate))
            {
                return false;
            }

            candidate.ModelIqSourceUpdatedAtLocal = sourceUpdatedLocal;
            candidate.ModelIqSourceUpdatedAtKnown = true;
            candidate.ModelIqRefreshedAtLocal = candidate.FetchedAtLocal;
            candidate.ModelIqRefreshedAtKnown = true;
            candidate.ModelIqRefreshSucceeded = true;
            ApplyCodexModelIqNormalRange(
                candidate,
                CodexModelIqWebsiteNormalLowScore,
                CodexModelIqWebsiteNormalHighScore);
            ApplyCodexModelIqDisplayMaxFromSource(modelIq, candidate);

            if (persistCatalog)
            {
                List<CodexRadarModelInfo> discovered = ExtractCodexRadarModelCatalog(modelIq);
                catalogUpdate = CodexRadarModelCatalog.MergeAndSave(
                    discovered,
                    IsCodexRadarCompleteCatalog(modelIq, discovered));
            }

            snapshot = candidate;
            return true;
        }
        catch
        {
            snapshot = null;
            catalogUpdate = null;
            return false;
        }
    }

    private static bool TryParseCodexRadarFourTaskStatus(
        Dictionary<string, object> root,
        string modelKey,
        bool persistCatalog,
        out CodexRadarSnapshot snapshot,
        out CodexRadarModelCatalogUpdate catalogUpdate)
    {
        snapshot = null;
        catalogUpdate = null;
        DateTime completedLocal;
        string roundId = GetQuotaString(root, "round_id");
        if (!string.Equals(GetQuotaString(root, "protocol"), CodexRadarFourTaskProtocol, StringComparison.Ordinal) ||
            !Regex.IsMatch(roundId, "\\A[A-Za-z0-9][A-Za-z0-9._-]{0,159}\\z", RegexOptions.CultureInvariant) ||
            !TryGetQuotaDate(GetQuotaObject(root, "author_test_interval"), "completed_at", out completedLocal))
        {
            return false;
        }

        List<Dictionary<string, object>> rows = GetQuotaObjectsFromArray(root, "rows");
        List<KeyValuePair<string, Dictionary<string, object>>> nodes =
            new List<KeyValuePair<string, Dictionary<string, object>>>();
        HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < rows.Count; i++)
        {
            Dictionary<string, object> row = rows[i];
            string key = GetCodexRadarIntelligencePointKey(row);
            double score, cost, seconds;
            string costKind = GetQuotaString(row, "cost_kind");
            if (!IsCodexRadarCodexIntelligencePoint(row) ||
                string.IsNullOrWhiteSpace(GetQuotaString(row, "effort")) || !seen.Add(key) ||
                !TryGetQuotaNumber(row, "score150", out score) || double.IsNaN(score) || double.IsInfinity(score) || score < 0 || score > 150 ||
                !TryGetQuotaNumber(row, "cost_usd", out cost) || double.IsNaN(cost) || double.IsInfinity(cost) || cost < 0 ||
                !TryGetQuotaNumber(row, "model_elapsed_seconds", out seconds) || double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0 ||
                (costKind != "api_equivalent_estimate" && costKind != "actual_api_cost"))
            {
                return false;
            }

            // These are whole-round amounts, not DeepSWE per-task averages. Retain the existing
            // transport DTO fields but carry the protocol through cache/projection to label units.
            // No passed/tasks/tokens are inferred from a weighted score, and old histories cannot
            // be merged across this benchmark boundary.
            nodes.Add(new KeyValuePair<string, Dictionary<string, object>>(key,
                new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
                {
                    { "date", completedLocal.ToString("o", CultureInfo.InvariantCulture) },
                    { "model", GetQuotaString(row, "model") },
                    { "reasoning_effort", GetQuotaString(row, "effort") },
                    { "score", score },
                    { "status", InferCodexModelIqStatusFromScore(score) },
                    { "average_cost_usd", cost },
                    { "average_task_seconds", seconds },
                    { "serial_task_seconds", seconds }
                }));
        }
        if (nodes.Count == 0) return false;
        Dictionary<string, object> modelIq = BuildCodexRadarIntelligenceModelIqRoot(nodes);
        CodexRadarSnapshot candidate = CodexRadarSnapshot.CreateDefault();
        Dictionary<string, object> selected = SelectCodexModelIqRoot(modelIq, modelKey);
        // A reviewed round is a tested subset, not an availability manifest. Publish the
        // whole roster even when the selected effort did not run; never borrow another score.
        if (selected != null && !TryApplyCodexModelIqStatus(selected, candidate)) return false;
        candidate.ModelIqBenchmark = CodexRadarFourTaskProtocol;
        candidate.ModelIqRoundId = roundId;
        candidate.ModelIqPassedKnown = false;
        candidate.ModelIqPassed = 0;
        candidate.ModelIqValidTasks = 0;
        candidate.CodexIqModels = ExtractCodexIqBoardModels(modelIq, modelKey);
        candidate.ModelIqSourceUpdatedAtLocal = completedLocal;
        candidate.ModelIqSourceUpdatedAtKnown = true;
        candidate.FetchedAtLocal = DateTime.Now;
        candidate.FetchedAtKnown = true;
        candidate.CheckedAtLocal = completedLocal;
        candidate.CheckedAtKnown = true;
        candidate.ModelIqRefreshedAtLocal = candidate.FetchedAtLocal;
        candidate.ModelIqRefreshedAtKnown = true;
        candidate.ModelIqRefreshSucceeded = true;
        candidate.ModelIqDisplayMaxScore = 150;
        candidate.ModelIqDisplayMaxScoreKnown = true;
        ApplyCodexModelIqNormalRange(candidate, CodexModelIqWebsiteNormalLowScore, CodexModelIqWebsiteNormalHighScore);
        if (persistCatalog)
        {
            // This is a tested roster, not a complete availability manifest. Missing untested
            // efforts must not advance the catalog's removal counters.
            catalogUpdate = CodexRadarModelCatalog.MergeAndSave(ExtractCodexRadarModelCatalog(modelIq), false);
        }
        snapshot = candidate;
        return true;
    }

    private static bool HasCodexRadarIntelligenceSchema(
        Dictionary<string, object> root,
        int expectedSchema)
    {
        double schema;
        return root != null &&
            TryGetQuotaNumber(root, "schema", out schema) &&
            Math.Abs(schema - expectedSchema) < 0.001;
    }

    private static bool IsSupportedCodexRadarRecommendationMode(
        Dictionary<string, object> root)
    {
        string mode = GetQuotaString(root, "recommendation_mode").Trim();
        // The site changed its published aggregate from arithmetic to weighted mean without
        // changing schema 1. Both modes expose the same authoritative comprehensive_points
        // contract; unknown algorithms still fail closed until their semantics are reviewed.
        return string.Equals(
                mode,
                CodexRadarArithmeticRecommendationMode,
                StringComparison.OrdinalIgnoreCase) ||
            string.Equals(
                mode,
                CodexRadarWeightedRecommendationMode,
                StringComparison.OrdinalIgnoreCase);
    }

    private static string GetCodexRadarIntelligencePointKey(Dictionary<string, object> point)
    {
        return point == null
            ? string.Empty
            : CodexRadarModelCatalog.BuildModelKey(
                GetQuotaString(point, "model"),
                GetQuotaString(point, "effort"),
                string.Empty);
    }

    private static bool IsCodexRadarCodexIntelligencePoint(Dictionary<string, object> point)
    {
        string key = GetCodexRadarIntelligencePointKey(point);
        if (!key.StartsWith("gpt_", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string harness = GetQuotaString(point, "harness").Trim();
        return harness.Length == 0 ||
            string.Equals(harness, "codex", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(harness, "openai-codex", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(harness, "openai_codex", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryGetCodexRadarIntelligenceSourceTime(
        Dictionary<string, object> root,
        out DateTime sourceUpdatedLocal)
    {
        sourceUpdatedLocal = DateTime.MinValue;
        string[] keys =
        {
            "software_source_updated_at",
            "visual_source_updated_at",
            "source_updated_at",
            "updated_at"
        };
        for (int i = 0; i < keys.Length; i++)
        {
            DateTime candidate;
            if (TryGetQuotaDate(root, keys[i], out candidate) &&
                (sourceUpdatedLocal == DateTime.MinValue || candidate > sourceUpdatedLocal))
            {
                sourceUpdatedLocal = candidate;
            }
        }

        if (sourceUpdatedLocal != DateTime.MinValue)
        {
            return true;
        }

        return TryGetQuotaDate(root, "generated_at", out sourceUpdatedLocal);
    }

    private static Dictionary<string, object> BuildCodexRadarIntelligenceModelNode(
        Dictionary<string, object> comprehensive,
        Dictionary<string, object> metric,
        DateTime sourceUpdatedLocal)
    {
        double iq;
        string model = GetQuotaString(comprehensive, "model").Trim();
        string effort = GetQuotaString(comprehensive, "effort").Trim();
        if (model.Length == 0 || effort.Length == 0 ||
            !TryGetQuotaNumber(comprehensive, "iq", out iq) ||
            iq < 0.0 || iq > MaxCodexModelIqScore)
        {
            return null;
        }

        Dictionary<string, object> node = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
        {
            { "date", sourceUpdatedLocal.ToString("o", CultureInfo.InvariantCulture) },
            { "model", model },
            { "reasoning_effort", effort },
            { "score", iq },
            { "status", InferCodexModelIqStatusFromScore(iq) }
        };

        double passed;
        double total = 0.0;
        if (TryGetQuotaNumber(metric, "passed", out passed))
        {
            node["passed"] = Math.Max(0.0, passed);
        }

        if ((!TryGetQuotaNumber(metric, "total", out total) || total <= 0.0) &&
            !TryGetQuotaNumber(metric, "valid_tasks", out total))
        {
            total = 0.0;
        }

        if (total > 0.0)
        {
            node["valid_tasks"] = total;
        }

        double averagePrice;
        if (TryGetQuotaNumber(metric, "average_price_usd", out averagePrice))
        {
            node["average_cost_usd"] = Math.Max(0.0, averagePrice);
        }

        double averageMinutes;
        if (TryGetQuotaNumber(metric, "average_minutes", out averageMinutes))
        {
            node["average_task_seconds"] = Math.Max(0.0, averageMinutes * 60.0);
            if (averageMinutes > 0.0 && total > 0.0)
            {
                node["serial_task_seconds"] = averageMinutes * 60.0 * total;
            }
        }

        double averageTokens;
        if (TryGetQuotaNumber(metric, "average_total_tokens", out averageTokens) &&
            averageTokens > 0.0 && total > 0.0)
        {
            // The new endpoint exposes per-run token average while the existing projection stores
            // the aggregate token input. Convert at the adapter boundary so downstream efficiency
            // and cache code keep their established unit and do not mix averages with totals.
            node["total_tokens"] = averageTokens * total;
        }

        return node;
    }

    private static Dictionary<string, object> BuildCodexRadarIntelligenceModelIqRoot(
        IList<KeyValuePair<string, Dictionary<string, object>>> points)
    {
        Dictionary<string, object> modelIq =
            new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, object> comparisons =
            new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; points != null && i < points.Count; i++)
        {
            KeyValuePair<string, Dictionary<string, object>> point = points[i];
            if (i == 0)
            {
                modelIq["latest"] = point.Value;
                continue;
            }

            comparisons[point.Key] = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
            {
                { "label", CodexRadarModelCatalog.GetDisplayLabel(string.Empty, point.Key) },
                { "latest", point.Value }
            };
        }

        modelIq["comparisons"] = comparisons;
        return modelIq;
    }

    private static string FormatCodexRadarIntelligenceProbe(
        CodexRadarProbeResponse metrics,
        CodexRadarProbeResponse insights,
        string modelKey)
    {
        StringBuilder builder = new StringBuilder();
        builder.AppendLine("Comprehensive intelligence endpoints:");
        builder.Append("  metrics ");
        AppendProbeTransportLine(builder, metrics);
        builder.Append("  insights ");
        AppendProbeTransportLine(builder, insights);
        if (metrics.TransportSucceeded && metrics.StatusCode >= 200 && metrics.StatusCode < 300)
        {
            CodexRadarSnapshot parsed;
            CodexRadarModelCatalogUpdate ignored;
            bool success = TryParseCodexRadarIntelligenceStatus(
                metrics.Content,
                insights.TransportSucceeded && insights.StatusCode >= 200 && insights.StatusCode < 300
                    ? insights.Content
                    : string.Empty,
                modelKey,
                false,
                out parsed,
                out ignored);
            builder.AppendLine("  parse=" + (success ? "ok" : "failed"));
            if (success && parsed != null)
            {
                builder.AppendLine("  models=" + parsed.CodexIqModels.Count.ToString(CultureInfo.InvariantCulture));
                builder.AppendLine("  selected_iq=" + parsed.ModelIqPassRatePercent.ToString("0.##", CultureInfo.InvariantCulture));
                builder.AppendLine("  source_updated_at=" + parsed.ModelIqSourceUpdatedAtLocal.ToString("o", CultureInfo.InvariantCulture));
            }
        }

        return builder.ToString().TrimEnd();
    }

    private static void RunCodexRadarCurrentContractSelfTest()
    {
        string metrics = "{\"protocol\":\"codex-four-weighted-150-v2\",\"round_id\":\"test\"," +
            "\"author_test_interval\":{\"completed_at\":\"2026-11-10T13:31:50Z\"},\"rows\":[" +
            "{\"model\":\"gpt-6-astra\",\"effort\":\"medium\",\"score150\":128.30,\"cost_usd\":1.92," +
            "\"cost_kind\":\"api_equivalent_estimate\",\"model_elapsed_seconds\":700.2}," +
            "{\"model\":\"gpt-6.1-terra\",\"effort\":\"max\",\"score150\":136.5,\"cost_usd\":0.91," +
            "\"cost_kind\":\"api_equivalent_estimate\",\"model_elapsed_seconds\":1844.1}]}";
        CodexRadarSnapshot snapshot;
        CodexRadarModelCatalogUpdate update;
        if (!TryParseCodexRadarIntelligenceStatus(metrics, string.Empty, "gpt_61_terra_max", false, out snapshot, out update) ||
            snapshot.ModelIqBenchmark != CodexRadarFourTaskProtocol || snapshot.ModelIqRoundId != "test" || snapshot.CodexIqModels.Count != 2 ||
            !snapshot.CodexIqModels[1].Current || Math.Abs(snapshot.CodexIqModels[1].Iq - 136.5) > 0.001 ||
            Math.Abs(snapshot.CodexIqModels[1].AverageTaskSeconds - 1844.1) > 0.001 ||
            snapshot.ModelIqPassedKnown || snapshot.ModelIqValidTasks != 0 || snapshot.ModelIqEfficiencyKnown ||
            snapshot.ModelIqSourceUpdatedAtLocal.ToUniversalTime() != new DateTime(2026, 11, 10, 13, 31, 50, DateTimeKind.Utc))
            throw new InvalidOperationException("Codex Radar four-task score/units/source adapter failed.");

        CodexRadarSnapshot previous = CodexRadarSnapshot.CreateDefault();
        previous.ModelIqHistory.Add(new CodexModelHistoryPoint { DateLocal = DateTime.Now.AddDays(-1), Score = 98 });
        int historyCount = snapshot.ModelIqHistory.Count;
        MergeCodexModelIqHistory(snapshot, previous);
        if (snapshot.ModelIqHistory.Count != historyCount)
            throw new InvalidOperationException("Codex Radar mixed different benchmark histories.");
        previous = snapshot.Clone();
        previous.ModelIqRoundId = "different-round-same-protocol";
        if (BuildCodexModelIqContentSignature(snapshot) == BuildCodexModelIqContentSignature(previous))
            throw new InvalidOperationException("Codex Radar content marker omitted round identity.");
        previous.ModelIqHistory.Add(new CodexModelHistoryPoint { DateLocal = DateTime.Now.AddDays(-1), Score = 98 });
        MergeCodexModelIqHistory(snapshot, previous);
        if (snapshot.ModelIqHistory.Count != historyCount)
            throw new InvalidOperationException("Codex Radar mixed different rounds under an unchanged protocol.");
        previous.ModelIqRoundId = snapshot.ModelIqRoundId;
        MergeCodexModelIqHistory(snapshot, previous);
        if (snapshot.ModelIqHistory.Count != historyCount + 1)
            throw new InvalidOperationException("Codex Radar rejected history within the same reviewed round.");
        previous.ModelIqRoundId = string.Empty;
        int mergedCount = snapshot.ModelIqHistory.Count;
        previous.ModelIqHistory.Add(new CodexModelHistoryPoint { DateLocal = DateTime.Now.AddDays(-2), Score = 90 });
        MergeCodexModelIqHistory(snapshot, previous);
        if (snapshot.ModelIqHistory.Count != mergedCount)
            throw new InvalidOperationException("Codex Radar trusted a legacy cache without round identity.");
        previous = snapshot.Clone();
        CodexRadarSnapshot failedRefresh = CodexRadarSnapshot.CreateDefault();
        failedRefresh.ModelIqKnown = true;
        PreserveCodexModelIqSnapshot(failedRefresh, previous);
        if (failedRefresh.ModelIqBenchmark != CodexRadarFourTaskProtocol || failedRefresh.ModelIqRoundId != "test" || failedRefresh.ModelIqRefreshSucceeded)
            throw new InvalidOperationException("Codex Radar failed refresh lost last-good round or hid stale state.");

        string laterMetrics = metrics.Replace("gpt-6-astra", "gpt-6.2-astra")
            .Replace("gpt-6.1-terra", "gpt-6.2-sol").Replace("\"test\"", "\"later-round\"");
        CodexRadarSnapshot untested;
        if (!TryParseCodexRadarIntelligenceStatus(laterMetrics, string.Empty, "gpt_56_sol_medium", false, out untested, out update) ||
            !HasCodexRadarReviewedRoster(untested) || !untested.ModelIqRefreshSucceeded ||
            untested.ModelIqKnown || untested.ModelIqHistory.Count != 0 || untested.CodexIqModels.Count != 2 ||
            untested.CodexIqModels[0].Key != "gpt_62_astra_medium" ||
            untested.CodexIqModels[1].Key != "gpt_62_sol_max" ||
            untested.CodexIqModels[0].Current || untested.CodexIqModels[1].Current)
            throw new InvalidOperationException("Codex Radar discarded a valid round when the selected effort was untested.");
        CodexRadarSnapshot overlaid = snapshot.Clone();
        CopyCodexModelIqSnapshot(overlaid, untested);
        PreserveCodexModelIqSnapshot(overlaid, snapshot);
        if (overlaid.ModelIqKnown || overlaid.ModelIqSourceUpdatedAtLocal != untested.ModelIqSourceUpdatedAtLocal ||
            overlaid.ModelIqRoundId != "later-round" || overlaid.ModelIqHistory.Count != 0 ||
            GetCodexRadarSnapshotHealth(overlaid) != ServiceHealthState.Normal)
            throw new InvalidOperationException("A prior selected score overwrote the fresh reviewed roster.");
        CodexRadarSnapshot fallback = snapshot.Clone();
        fallback.ModelIqRefreshSucceeded = false;
        PreserveCodexModelIqSnapshot(fallback, untested);
        if (fallback.ModelIqKnown || fallback.ModelIqRefreshSucceeded || fallback.ModelIqRoundId != "later-round")
            throw new InvalidOperationException("A failed refresh lost the cached untested roster.");

        string[] rejected = { metrics.Replace("weighted-150-v2", "weighted-150-v3"),
            metrics.Replace("136.5", "151"), metrics.Replace("gpt-6.1-terra", "gpt-6-astra").Replace("\"max\"", "\"medium\""),
            metrics.Replace("completed_at", "not_completed_at"),
            metrics.Replace("\"effort\":\"medium\"", "\"effort\":\"\""),
            metrics.Replace("136.5", "\"NaN\""), metrics.Replace("1.92", "\"Infinity\""),
            metrics.Replace("1844.1", "-1"), metrics.Replace("api_equivalent_estimate", "unknown"),
            metrics.Replace("\"round_id\":\"test\"", "\"round_id\":\"\""),
            metrics.Replace("\"round_id\":\"test\"", "\"round_id\":\"bad\\ncache=value\"") };
        for (int i = 0; i < rejected.Length; i++)
            if (TryParseCodexRadarIntelligenceStatus(rejected[i], string.Empty, "gpt_6_astra_medium", false, out snapshot, out update))
                throw new InvalidOperationException("Codex Radar accepted an invalid four-task contract.");

        string html = "<section class=\"qr-section qr-status\" id=\"quota-reset-status\">" +
            "<p class=\"qr-updated\">更新 <time datetime=\"2026-11-10T07:41:00Z\">2026-11-10 15:41</time></p>" +
            "<article class=\"qr-track\" data-qr-track=\"hard_reset\"><p><span>硬重置</span><em class=\"qr-state\">已完成</em></p>" +
            "<strong class=\"qr-track-headline\">Day 23 重置完成 · 官方确认</strong></article>" +
            "<article class=\"qr-track\" data-qr-track=\"banked_reset\"><p><span>发重置卡</span><em class=\"qr-state\">已发放</em></p>" +
            "<strong class=\"qr-track-headline\">Banked 2/2</strong></article></section>";
        if (!TryParseCodexRadarHtmlFallbackStatus(html, out snapshot) || !snapshot.ResetRadarKnown ||
            snapshot.ResetCardStatus != "已发放" || snapshot.ResetCardDescription != "Banked 2/2" ||
            snapshot.HardResetStatus != "已完成" || snapshot.HardResetDescription != "Day 23 重置完成 · 官方确认" ||
            !snapshot.ResetRadarUpdatedAtKnown || snapshot.ResetEventKnown ||
            snapshot.ResetRadarUpdatedAtLocal.ToUniversalTime() != new DateTime(2026, 11, 10, 7, 41, 0, DateTimeKind.Utc))
            throw new InvalidOperationException("Codex Radar paired STATUS tracks failed or card issuance became a hard reset.");
        if (TryParseCodexRadarHtmlFallbackStatus(html.Replace("data-qr-track=\"hard_reset\"", "data-qr-track=\"other\"").Replace("硬重置", "other"), out snapshot))
            throw new InvalidOperationException("Codex Radar accepted an incomplete STATUS pair.");
        string confirmedHtml = "<section id=\"quota-reset-status\" class=\"qr-status\">" +
            "<p class=\"qr-updated\">页面更新 <time datetime=\"2026-11-15T07:27:49Z\">11-15</time></p>" +
            "<article class=\"qr-track\" data-qr-track=\"hard_reset\" data-qr-state=\"completed\">" +
            "<p><span>最近一次额度重置</span></p><strong>Day 23 重置完成</strong>" +
            "<p class=\"qr-confirmation\">官方于 2026-10-28 确认完成</p></article>" +
            "<article class=\"qr-track\" data-qr-track=\"banked_reset\" data-qr-state=\"completed\">" +
            "<p><span>最近一次重置卡发放</span></p><strong>已发卡</strong>" +
            "<p class=\"qr-confirmation\">2026-11-13 官方宣布启动，站长确认已发卡。</p></article></section>";
        if (!TryParseCodexRadarHtmlFallbackStatus(confirmedHtml, out snapshot) || !snapshot.ResetRadarKnown || snapshot.ResetEventKnown ||
            snapshot.ResetCardStatus != "已发卡" || snapshot.ResetCardDescription != "2026-11-13 官方宣布启动，站长确认已发卡。" ||
            snapshot.HardResetStatus != "已完成" || snapshot.HardResetDescription != "Day 23 重置完成 · 官方于 2026-10-28 确认完成" ||
            snapshot.ResetRadarUpdatedAtLocal.ToUniversalTime() != new DateTime(2026, 11, 15, 7, 27, 49, DateTimeKind.Utc))
            throw new InvalidOperationException("Codex Radar dated confirmations fell back to column labels or invented a reset event.");
        if (TryParseCodexRadarHtmlFallbackStatus(confirmedHtml.Replace("qr-confirmation", "unrecognized"), out snapshot))
            throw new InvalidOperationException("Codex Radar accepted structured tracks without confirmations.");
        const string stationmasterConfirmation = "站长确认完成。";
        const string visibleScope = "具体时分和用户范围未说明。";
        const string foldedEvidence = "<details><p class=\"qr-track-detail\">折叠证据不能代替可见说明。</p></details>";
        string dateOnlyHtml = confirmedHtml.Replace("Day 23 重置完成", "12 月 15 日共享额度重置")
            .Replace("官方于 2026-10-28 确认完成</p>", stationmasterConfirmation + "</p>" +
                "<p class=\"qr-track-detail\">" + visibleScope + "</p>" + foldedEvidence);
        const string dateOnlyDescription = "12 月 15 日共享额度重置 · " + stationmasterConfirmation;
        if (!TryParseCodexRadarHtmlFallbackStatus(dateOnlyHtml, out snapshot) || snapshot.ResetEventKnown ||
            snapshot.HardResetStatus != "已完成" || snapshot.HardResetDescription != dateOnlyDescription + " " + visibleScope ||
            !TryParseCodexRadarHtmlFallbackStatus(dateOnlyHtml.Replace(visibleScope, ""), out snapshot) ||
            snapshot.HardResetDescription != dateOnlyDescription || snapshot.ResetEventKnown)
            throw new InvalidOperationException("Codex Radar lost a visible reset scope caveat or treated date-only evidence as a timed event.");
        string pendingHtml = confirmedHtml.Replace("banked_reset\" data-qr-state=\"completed", "banked_reset\" data-qr-state=\"in_progress")
            .Replace("<strong>已发卡</strong>", "<strong>补偿重置卡到账待核</strong>")
            .Replace("2026-11-13 官方宣布启动，站长确认已发卡。</p>",
                "</p><p class=\"qr-track-detail\">官方宣布补发。各账号实际到账时分仍未知。</p>" +
                "<details><p class=\"qr-track-detail\">不使用折叠证据作为说明。</p></details>");
        if (!TryParseCodexRadarHtmlFallbackStatus(pendingHtml, out snapshot) || !snapshot.ResetRadarKnown ||
            snapshot.ResetEventKnown || snapshot.ResetCardStatus != "到账待核" ||
            snapshot.ResetCardDescription != "各账号实际到账时分仍未知。" ||
            TryParseCodexRadarHtmlFallbackStatus(pendingHtml.Replace("官方宣布补发。各账号实际到账时分仍未知。", string.Empty), out snapshot))
            throw new InvalidOperationException("Codex Radar treated a pending card as confirmed or used a caption/evidence as its description.");
        Console.WriteLine("Codex Radar current public contracts: PASS reviewed roster without selected score, round boundary, paired reset tracks and visible caveats");
    }

    private static void RunCodexRadarIntelligenceAdapterSelfTest()
    {
        string metrics =
            "{\"schema\":3,\"points\":[" +
            "{\"model\":\"gpt-6-astra\",\"effort\":\"medium\",\"passed\":77,\"total\":110,\"iq\":105," +
            "\"average_price_usd\":2.25,\"average_minutes\":10,\"average_total_tokens\":1000000}," +
            "{\"model\":\"gpt-5.6-sol\",\"effort\":\"medium\",\"passed\":72,\"total\":112,\"iq\":96.43," +
            "\"average_price_usd\":1.5,\"average_minutes\":8,\"average_total_tokens\":800000}]}";
        string insights =
            "{\"schema\":1,\"recommendation_mode\":\"comprehensive_weighted_mean\"," +
            "\"software_source_updated_at\":\"2026-09-07T11:20:00+09:00\"," +
            "\"visual_source_updated_at\":\"2026-09-07T11:10:00+09:00\"," +
            "\"comprehensive_points\":[" +
            "{\"model\":\"gpt-6-astra\",\"effort\":\"medium\",\"iq\":121.25,\"samples\":8}," +
            "{\"model\":\"gpt-5.6-sol\",\"effort\":\"medium\",\"iq\":94.5,\"samples\":86}]}";
        CodexRadarSnapshot snapshot;
        CodexRadarModelCatalogUpdate update;
        bool parsed = TryParseCodexRadarIntelligenceStatus(
                metrics,
                insights,
                "gpt_6_astra_medium",
                false,
                out snapshot,
                out update);
        if (!parsed ||
            snapshot == null || !snapshot.ModelIqKnown ||
            snapshot.ModelIqPassRatePercent != 121 ||
            snapshot.ModelIqPassed != 77 || snapshot.ModelIqValidTasks != 110 ||
            Math.Abs(snapshot.ModelIqEfficiencyTotalTokens - 110000000.0) > 1.0 ||
            Math.Abs(snapshot.ModelIqEfficiencySerialSeconds - 66000.0) > 1.0 ||
            snapshot.CodexIqModels.Count != 2 ||
            !snapshot.CodexIqModels[0].Current ||
            Math.Abs(snapshot.CodexIqModels[0].Iq - 121.25) > 0.001 ||
            !snapshot.ModelIqSourceUpdatedAtKnown ||
            snapshot.ModelIqSourceUpdatedAtLocal.ToUniversalTime() !=
                new DateTime(2026, 9, 7, 2, 20, 0, DateTimeKind.Utc))
        {
            throw new InvalidOperationException(
                "Codex Radar comprehensive-intelligence adapter self-test failed." +
                " parsed=" + parsed.ToString(CultureInfo.InvariantCulture) +
                " snapshot=" + (snapshot == null ? "null" : "present") +
                " known=" + (snapshot != null && snapshot.ModelIqKnown).ToString(CultureInfo.InvariantCulture) +
                " iq=" + (snapshot != null ? snapshot.ModelIqPassRatePercent : -1.0).ToString(CultureInfo.InvariantCulture) +
                " passed=" + (snapshot != null ? snapshot.ModelIqPassed : -1).ToString(CultureInfo.InvariantCulture) +
                " tasks=" + (snapshot != null ? snapshot.ModelIqValidTasks : -1).ToString(CultureInfo.InvariantCulture) +
                " tokens=" + (snapshot != null ? snapshot.ModelIqEfficiencyTotalTokens : -1.0).ToString(CultureInfo.InvariantCulture) +
                " seconds=" + (snapshot != null ? snapshot.ModelIqEfficiencySerialSeconds : -1.0).ToString(CultureInfo.InvariantCulture) +
                " models=" + (snapshot != null && snapshot.CodexIqModels != null ? snapshot.CodexIqModels.Count : -1).ToString(CultureInfo.InvariantCulture) +
                " current0=" + (snapshot != null && snapshot.CodexIqModels != null && snapshot.CodexIqModels.Count > 0 && snapshot.CodexIqModels[0].Current).ToString(CultureInfo.InvariantCulture) +
                " source=" + (snapshot != null && snapshot.ModelIqSourceUpdatedAtKnown ? snapshot.ModelIqSourceUpdatedAtLocal.ToString("o", CultureInfo.InvariantCulture) : "unknown"));
        }

        CodexRadarSnapshot overlaid = CodexRadarSnapshot.CreateDefault();
        overlaid.ModelIqSourceUpdatedAtLocal = new DateTime(2026, 7, 13, 0, 0, 0, DateTimeKind.Local);
        overlaid.ModelIqSourceUpdatedAtKnown = true;
        CopyCodexModelIqSnapshot(overlaid, snapshot);
        if (!overlaid.ModelIqSourceUpdatedAtKnown ||
            overlaid.ModelIqSourceUpdatedAtLocal != snapshot.ModelIqSourceUpdatedAtLocal)
        {
            throw new InvalidOperationException(
                "Codex Radar intelligence overlay retained the compatibility source timestamp.");
        }

        if (TryParseCodexRadarIntelligenceStatus(
                metrics.Replace("\"schema\":3", "\"schema\":4"),
                insights,
                "gpt_6_astra_medium",
                false,
                out snapshot,
                out update))
        {
            throw new InvalidOperationException("Codex Radar intelligence adapter accepted an unsupported schema.");
        }

        if (!TryParseCodexRadarIntelligenceStatus(
                metrics,
                insights.Replace(
                    CodexRadarWeightedRecommendationMode,
                    CodexRadarArithmeticRecommendationMode),
                "gpt_6_astra_medium",
                false,
                out snapshot,
                out update))
        {
            throw new InvalidOperationException("Codex Radar intelligence adapter rejected the legacy arithmetic mode.");
        }

        if (TryParseCodexRadarIntelligenceStatus(
                metrics,
                insights.Replace(
                    CodexRadarWeightedRecommendationMode,
                    "comprehensive_unknown_mean"),
                "gpt_6_astra_medium",
                false,
                out snapshot,
                out update))
        {
            throw new InvalidOperationException("Codex Radar intelligence adapter accepted an unknown recommendation mode.");
        }

        string currentMetrics =
            "{\"schema\":3,\"source_updated_at\":\"2026-10-07T16:00:00+08:00\",\"points\":[" +
            "{\"model\":\"gpt-6.1-sol\",\"effort\":\"medium\",\"passed\":83,\"valid_tasks\":112,\"iq\":118.75," +
            "\"average_price_usd\":1.75,\"average_minutes\":7.5,\"average_total_tokens\":900000}," +
            "{\"model\":\"gpt-6-astra\",\"effort\":\"high\",\"passed\":79,\"valid_tasks\":112,\"iq\":113.5}]}";
        string currentInsights =
            "{\"schema\":1,\"recommendations\":[],\"alerts\":[]}";
        if (!TryParseCodexRadarIntelligenceStatus(
                currentMetrics,
                currentInsights,
                "gpt_61_sol_medium",
                false,
                out snapshot,
                out update) ||
            snapshot == null ||
            !snapshot.ModelIqKnown ||
            snapshot.ModelIqPassRatePercent != 119 ||
            snapshot.ModelIqPassed != 83 ||
            snapshot.ModelIqValidTasks != 112 ||
            snapshot.CodexIqModels.Count != 2 ||
            !string.Equals(snapshot.CodexIqModels[0].Key, "gpt_61_sol_medium", StringComparison.Ordinal) ||
            !snapshot.CodexIqModels[0].Current ||
            snapshot.ModelIqSourceUpdatedAtLocal.ToUniversalTime() !=
                new DateTime(2026, 10, 7, 8, 0, 0, DateTimeKind.Utc))
        {
            throw new InvalidOperationException(
                "Codex Radar current schema-3 IQ cache adapter self-test failed.");
        }
    }
}
