using System.Security.Cryptography;
using System.Text.Json;

namespace XCL2.App.Services;

internal static partial class AiUtilityTools
{
    private static void RegisterCodecs(AiToolRegistry r)
    {
        r.Add("codec_base64_encode", "utility", "将 UTF-8 文本编码为标准 Base64。", "text:string", AiToolScope.Pure,
            (c, a, ct) => AiToolResult.Text(Bounded(Convert.ToBase64String(StrictUtf8.GetBytes(Str(a, "text"))))));
        r.Add("codec_base64_decode", "utility", "将标准 Base64 严格解码为 UTF-8 文本。", "encoded:string", AiToolScope.Pure,
            (c, a, ct) => AiToolResult.Text(StrictUtf8.GetString(Convert.FromBase64String(Str(a, "encoded")))));
        r.Add("codec_hex_encode", "utility", "输出文本 UTF-8 字节对应的十六进制字符串。", "text:string", AiToolScope.Pure,
            (c, a, ct) => AiToolResult.Text(Bounded(Convert.ToHexString(StrictUtf8.GetBytes(Str(a, "text"))))));
        r.Add("codec_hex_decode", "utility", "将偶数位十六进制字符串解码为 UTF-8 文本。", "encoded:string", AiToolScope.Pure,
            (c, a, ct) => AiToolResult.Text(StrictUtf8.GetString(Convert.FromHexString(Str(a, "encoded")))));
        r.Add("codec_url_encode", "utility", "将一个 URL 路径片段或参数值按 UTF-8 百分号编码。", "text:string", AiToolScope.Pure,
            (c, a, ct) => AiToolResult.Text(Bounded(Uri.EscapeDataString(Str(a, "text")))));
        r.Add("codec_url_decode", "utility", "将一个百分号编码的 URL 片段还原为 UTF-8 文本，保留字面加号。", "encoded:string", AiToolScope.Pure,
            (c, a, ct) => DecodeUrl(Str(a, "encoded")));
        r.Add("hash_text", "utility", "计算 UTF-8 文本的摘要，algorithm 可选 SHA1、SHA256（默认）、SHA384、SHA512。", "text:string algorithm?:string", AiToolScope.Pure,
            (c, a, ct) => AiToolResult.Text(Convert.ToHexString(Digest(a)).ToLowerInvariant()));
        r.Add("hash_verify", "utility", "验证 UTF-8 文本是否匹配给定的十六进制摘要。algorithm 可选 SHA1、SHA256（默认）、SHA384、SHA512。", "text:string expected:string algorithm?:string", AiToolScope.Pure,
            (c, a, ct) => VerifyDigest(a));
    }

    private static AiToolResult DecodeUrl(string encoded)
    {
        var source = StrictUtf8.GetBytes(encoded);
        int write = 0;
        for (int read = 0; read < source.Length; read++)
        {
            if (source[read] != '%') { source[write++] = source[read]; continue; }
            if (read + 2 >= source.Length || !Uri.IsHexDigit((char)source[read + 1]) || !Uri.IsHexDigit((char)source[read + 2]))
                throw new FormatException("百分号后面需要两个十六进制数字。");
            source[write++] = (byte)((Uri.FromHex((char)source[read + 1]) << 4) | Uri.FromHex((char)source[read + 2]));
            read += 2;
        }
        return AiToolResult.Text(StrictUtf8.GetString(source, 0, write));
    }

    private static byte[] Digest(JsonElement a)
    {
        var bytes = StrictUtf8.GetBytes(Str(a, "text"));
        return Choice(a, "algorithm", "sha256") switch
        {
            "sha1" => SHA1.HashData(bytes), "sha256" => SHA256.HashData(bytes),
            "sha384" => SHA384.HashData(bytes), "sha512" => SHA512.HashData(bytes),
            _ => throw new ArgumentException("未知摘要算法。")
        };
    }

    private static AiToolResult VerifyDigest(JsonElement a)
    {
        var expected = Convert.FromHexString(Str(a, "expected", 128));
        var actual = Digest(a);
        if (expected.Length != actual.Length) throw new FormatException("摘要长度与所选算法不符。");
        return AiToolResult.Json(new { matches = CryptographicOperations.FixedTimeEquals(expected, actual) });
    }
}
