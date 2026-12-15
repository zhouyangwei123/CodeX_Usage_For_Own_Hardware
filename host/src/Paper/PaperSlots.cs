using System;
using CodexToolsHost.Model;
using CodexToolsHost.Quota;
using CodexToolsHost.Usage;

namespace CodexToolsHost.Paper
{
    internal enum PaperSlotContent { QuotaDual, Heatmap70d, Heatmap24h, WeChatQr, EndOfDayReceipt, Note, TokenDetail }

    internal static class PaperSlots
    {
        private static readonly string[] Ids = { "quota_dual", "heatmap_70d", "heatmap_24h", "wechat_qr", "eod_receipt", "note", "token_detail" };
        private static readonly string[] Labels = { "双平台额度", "70 天热力图", "24 小时热力图", "微信二维码", "今日统计小票", "手动便签", "Codex 用量明细" };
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
            if (value == "image") return PaperSlotContent.WeChatQr;
            if (value == "webhook") return PaperSlotContent.Note;
            int index = Array.IndexOf(Ids, value);
            return index >= 0 ? (PaperSlotContent)index : Defaults[slot];
        }

        internal static bool UsesQuota(PaperSlotContent content)
        {
            return content == PaperSlotContent.QuotaDual || content == PaperSlotContent.EndOfDayReceipt;
        }

        internal static bool UsesUsage(PaperSlotContent content)
        {
            return UsesQuota(content) || content == PaperSlotContent.TokenDetail || content == PaperSlotContent.Heatmap70d || content == PaperSlotContent.Heatmap24h;
        }

        internal static byte[] Render(PaperSlotContent content, QuotaSnapshot codex, AntigravityQuota antigravity,
            UsageReport usage, string note, DateTimeOffset now, bool showReset, string signoff, string qrPhone,
            bool noteAutoNumber = false)
        {
            switch (content)
            {
                case PaperSlotContent.QuotaDual: return PaperRender.QuotaDual(codex, antigravity, now, showReset, usage);
                case PaperSlotContent.Heatmap70d: return PaperRender.Heatmap(usage, now);
                case PaperSlotContent.Heatmap24h: return PaperRender.Heatmap(usage, now, "24h");
                case PaperSlotContent.TokenDetail: return PaperRender.TokenDetail(usage, now);
                case PaperSlotContent.WeChatQr: return PaperRender.WeChatQr(qrPhone, now);
                case PaperSlotContent.EndOfDayReceipt:
                    return PaperRender.EndOfDayStartup(PaperRender.SummarizeDay(usage, codex, antigravity, now, signoff), "receipt");
                case PaperSlotContent.Note: return PaperRender.Note(note, now, false, noteAutoNumber);
                default: throw new ArgumentOutOfRangeException("content");
            }
        }
    }
}
