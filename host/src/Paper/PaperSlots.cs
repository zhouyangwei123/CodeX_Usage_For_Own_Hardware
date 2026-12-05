using System;
using CodexToolsHost.Model;
using CodexToolsHost.Quota;
using CodexToolsHost.Usage;

namespace CodexToolsHost.Paper
{
    internal enum PaperSlotContent { QuotaDual, QuotaCodex, Heatmap70d, Heatmap24h, TokenCurve, Note, Webhook }

    internal static class PaperSlots
    {
        private static readonly string[] Ids = { "quota_dual", "quota_codex", "heatmap_70d", "heatmap_24h", "token_curve", "note", "webhook" };
        private static readonly string[] Labels = { "双平台额度", "Codex 额度", "70 天热力图", "24 小时热力图", "Token 曲线", "手动便签", "Webhook" };
        private static readonly PaperSlotContent[] Defaults = { PaperSlotContent.QuotaDual, PaperSlotContent.Heatmap70d, PaperSlotContent.Note };

        internal const int Count = 3;
        internal static string[] Choices() { return (string[])Labels.Clone(); }
        internal static string Id(PaperSlotContent content) { return Ids[(int)content]; }
        internal static string Label(PaperSlotContent content) { return Labels[(int)content]; }

        internal static PaperSlotContent Resolve(AppConfig config, byte slot)
        {
            if (slot >= Count) throw new ArgumentOutOfRangeException("slot");
            string value = config == null ? null : config.GetPaperSlot(slot);
            int index = Array.IndexOf(Ids, value);
            return index >= 0 ? (PaperSlotContent)index : Defaults[slot];
        }

        internal static bool UsesQuota(PaperSlotContent content)
        {
            return content == PaperSlotContent.QuotaDual || content == PaperSlotContent.QuotaCodex;
        }

        internal static bool UsesUsage(PaperSlotContent content)
        {
            return content == PaperSlotContent.Heatmap70d || content == PaperSlotContent.Heatmap24h || content == PaperSlotContent.TokenCurve;
        }

        internal static byte[] Render(PaperSlotContent content, QuotaSnapshot codex, AntigravityQuota antigravity,
            UsageReport usage, string note, DateTimeOffset now, bool showReset)
        {
            switch (content)
            {
                case PaperSlotContent.QuotaDual: return PaperRender.QuotaDual(codex, antigravity, now, showReset);
                case PaperSlotContent.QuotaCodex: return PaperRender.Quota(codex, now, showReset, false);
                case PaperSlotContent.Heatmap70d: return PaperRender.Heatmap(usage, now);
                case PaperSlotContent.Heatmap24h: return PaperRender.Heatmap(usage, now, "24h");
                case PaperSlotContent.TokenCurve: return PaperRender.Curve(usage, now, true);
                case PaperSlotContent.Note: return PaperRender.Note(note, now, false);
                case PaperSlotContent.Webhook: return PaperRender.WebhookPlaceholder();
                default: throw new ArgumentOutOfRangeException("content");
            }
        }
    }
}
