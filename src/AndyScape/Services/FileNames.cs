using System.Security.Cryptography;
using System.Text;

namespace AndyScape.Services;

/// <summary>Turns IDs, which can hold whole web addresses, into file names that are different for each.</summary>
public static class FileNames
{
    private const int Readable = 60;

    public static string For(string id)
    {
        var name = string.Concat(id.Take(Readable).Select(c => char.IsAsciiLetterOrDigit(c) || c == '_' ? c : '-')).ToLowerInvariant();
        return $"{name}-{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..8]}";
    }
}
