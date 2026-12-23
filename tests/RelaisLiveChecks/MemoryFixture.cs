using System.Security.Cryptography;

namespace GlpiPilot.Runtime
{
    public sealed partial class PilotApplication
    {
        // The memory is sealed by a key of the check where the account of Windows is not there.
        public void SealRelaisMemoryFixture(byte[]? fixedKey = null)
        {
            var key = fixedKey ?? RandomNumberGenerator.GetBytes(32);
            RelaisTestCipher = new(plain =>
            {
                var closed = new byte[28 + plain.Length];
                RandomNumberGenerator.Fill(closed.AsSpan(0, 12));
                using var aes = new AesGcm(key, 16);
                aes.Encrypt(closed.AsSpan(0, 12), plain, closed.AsSpan(28), closed.AsSpan(12, 16));
                return closed;
            }, closed =>
            {
                var plain = new byte[closed.Length - 28];
                using var aes = new AesGcm(key, 16);
                aes.Decrypt(closed.AsSpan(0, 12), closed.AsSpan(28), closed.AsSpan(12, 16), plain);
                return plain;
            });
        }
        public static bool KbzaEligibleSolutionFixture(GlpiPilot.Core.RelaisLiveEvidence block) => KbzaEligibleSolution(block);
    }
}
