using System;
using CodexToolsHost.Model;
using CodexToolsHost.Quota;
using CodexToolsHost.Usage;

namespace CodexToolsHost.Paper
{
    internal enum PaperSlotContent { QuotaDual, Heatmap70d, Heatmap24h, Image, Note, Webhook }

    internal static class PaperSlots
    {
        private static readonly string[] Ids = { "quota_dual", "heatmap_70d", "heatmap_24h", "image", "note", "webhook" };
        private static readonly string[] Labels = { "双平台额度", "70 天热力图", "24 小时热力图", "固定图片 / 二维码", "手动便签", "Webhook" };
        private static readonly PaperSlotContent[] Defaults = { PaperSlotContent.QuotaDual, PaperSlotContent.Heatmap70d, PaperSlotContent.Note };

        internal const int Count = 3;
        internal static string[] Choices() { return (string[])Labels.Clone(); }
        internal static string Id(PaperSlotContent content) { return Ids[(int)content]; }
        internal static string Label(PaperSlotContent content) { return Labels[(int)content]; }

        internal static PaperSlotContent Resolve(AppConfig config, byte slot)
        {
            if (slot >= Count) throw new ArgumentOutOfRangeException("slot");
            string value = config == null ? null : config.GetPaperSlot(slot);
            if (value == "quota_codex") return PaperSlotContent.QuotaDual;
            if (value == "token_curve") return PaperSlotContent.Heatmap70d;
            int index = Array.IndexOf(Ids, value);
            return index >= 0 ? (PaperSlotContent)index : Defaults[slot];
        }

        internal static bool UsesQuota(PaperSlotContent content)
        {
            return content == PaperSlotContent.QuotaDual;
        }

        internal static bool UsesUsage(PaperSlotContent content)
        {
            return content == PaperSlotContent.Heatmap70d || content == PaperSlotContent.Heatmap24h;
        }

        internal static byte[] Render(PaperSlotContent content, QuotaSnapshot codex, AntigravityQuota antigravity,
            UsageReport usage, string note, DateTimeOffset now, bool showReset)
        {
            switch (content)
            {
                case PaperSlotContent.QuotaDual: return PaperRender.QuotaDual(codex, antigravity, now, showReset);
                case PaperSlotContent.Heatmap70d: return PaperRender.Heatmap(usage, now);
                case PaperSlotContent.Heatmap24h: return PaperRender.Heatmap(usage, now, "24h");
                case PaperSlotContent.Image: return PaperRender.FixedImagePlaceholder();
                case PaperSlotContent.Note: return PaperRender.Note(note, now, false);
                case PaperSlotContent.Webhook: return PaperRender.WebhookPlaceholder();
                default: throw new ArgumentOutOfRangeException("content");
            }
        }
    }
}
