using System.Security.Cryptography;
using System.Text;

namespace TacitContext.Core.Configuration;

internal static class ContentHash
{
    public static string Of(string text) => Of(Encoding.UTF8.GetBytes(text));

    public static string Of(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
