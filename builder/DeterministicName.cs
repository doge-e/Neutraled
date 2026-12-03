using System.Security.Cryptography;
using System.Text;

namespace Neutraled.Builder;

/// <summary>
/// Names for generated resources (texture pages, TPIs) derived from their content.
/// Task 40: these used to carry a random Guid suffix, so two deploys of the same
/// inputs produced different bytes; the recorded product fingerprint could therefore
/// never match across runs and every byte-level comparison was a false alarm.
/// Same inputs must produce the same names for the deploy artifact to be reproducible.
/// </summary>
internal static class DeterministicName
{
    /// <summary>
    /// Name for one generated resource. The seed must describe the layout (definition name, page size,
    /// glyph range), never the encoded PNG: the encoder is not byte-stable, so hashing its output would
    /// put the instability straight back into the name.
    /// </summary>
    public static string Of(string prefix, string seed)
        => prefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(seed))).ToLowerInvariant()[..8];
}