using MTCore.Entities.Modem.Events;
using MTCore.Entities.Phone.Message;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace MTInfrastructure.Helpers
{
    public record LongSmsText(string Text, int PartsReceived, int PartsExpected, bool HasUnreadableText)
    {
        public bool IsIncomplete => PartsReceived < PartsExpected;
    }

    public static class LongSms
    {
        public const string MissingPart = "[missing part]";
        public static readonly TimeSpan PartWait = TimeSpan.FromMinutes(2);
        public static readonly TimeSpan MatchLimit = TimeSpan.FromHours(24);

        public static (LongSmsData Message, bool IsAdded) Add(IEnumerable<LongSmsData> known, string modemImei, SmsPart part, DateTime now)
        {
            var bytes = MemoryMarshal.AsBytes(part.Text.AsSpan()).ToArray();
            var hash = SHA256.HashData(bytes);
            var candidates = known.Where(m => IsSame(m, modemImei, part) && IsOpen(m, now)).OrderByDescending(m => m.FirstPartAt).ThenByDescending(m => m.Id, StringComparer.Ordinal).ToList();

            var repeated = candidates.FirstOrDefault(m => m.Parts.Any(p => p.Number == part.PartNumber && p.Hash.SequenceEqual(hash)));
            if (repeated != null) return (repeated, false);

            var message = candidates.FirstOrDefault();
            if (message == null || message.IsComplete || message.Parts.Any(p => p.Number == part.PartNumber))
            {
                message = new LongSmsData
                {
                    ModemIMEI = modemImei,
                    Sender = part.Sender,
                    Reference = part.Reference!.Value,
                    IsLongReference = part.IsLongReference,
                    PartCount = part.PartCount,
                    FirstPartAt = now
                };
            }

            message.Parts.Add(new LongSmsPartData { Number = part.PartNumber, Text = bytes, Hash = hash, HasUnreadableText = part.HasUnreadableText });
            message.LastPartAt = now;
            message.IsComplete = message.Parts.Count == message.PartCount;
            return (message, true);
        }

        public static bool IsOpen(LongSmsData message, DateTime now) => now - message.FirstPartAt < MatchLimit;

        public static bool IsDue(LongSmsData message, DateTime now)
        {
            return !message.IsStored && (message.IsComplete || now - message.LastPartAt >= PartWait);
        }

        public static LongSmsText Join(LongSmsData message)
        {
            var text = new StringBuilder();
            bool isMissing = false;
            for (int number = 1; number <= message.PartCount; number++)
            {
                var part = message.Parts.FirstOrDefault(p => p.Number == number);
                if (part?.Text != null) text.Append(MemoryMarshal.Cast<byte, char>(part.Text));
                else if (!isMissing) text.Append(MissingPart);
                isMissing = part?.Text == null;
            }
            return new LongSmsText(CleanSurrogates(text), message.Parts.Count, message.PartCount, message.Parts.Any(p => p.HasUnreadableText));
        }

        public static void RemoveTexts(LongSmsData message)
        {
            foreach (var part in message.Parts) part.Text = null;
        }

        private static bool IsSame(LongSmsData message, string modemImei, SmsPart part)
        {
            return message.ModemIMEI == modemImei && message.Sender == part.Sender && message.Reference == part.Reference
                && message.IsLongReference == part.IsLongReference && message.PartCount == part.PartCount;
        }

        private static string CleanSurrogates(StringBuilder text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) i++;
                else if (char.IsSurrogate(text[i])) text[i] = '\uFFFD';
            }
            return text.ToString();
        }
    }
}