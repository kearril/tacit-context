using TacitContext.Core.Transcripts;

namespace TacitContext.Core.Tests;

// Token-shaped literals are split so repository secret scanners do not flag the fixtures themselves.
public sealed class SecretRedactorTests
{
    private const string Context7Key = "ctx7sk-9fK2mZ7pQ4vR8sT1wX3yA6bC0dE5gH2jK8lM";

    private static (string Text, int Count) Redact(string text)
    {
        var result = SecretRedactor.Default.Redact([text]);
        return (result.Texts[0], result.Counts[0]);
    }

    [Theory]
    [InlineData("Authorization: Bearer " + "abc123def456ghi", "Authorization: Bearer [REDACTED]")]
    [InlineData("Authorization: Token " + "abc123def456ghi", "Authorization: Token [REDACTED]")]
    [InlineData("Basic " + "dXNlcjpwYXNzd29yZDEyMzQ1Njc4", "Basic [REDACTED]")]
    [InlineData("https://admin:" + "p@ss@w0rd@host.example/x", "https://[REDACTED]@host.example/x")]
    [InlineData("eyJ" + "hbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.abcdefghijk123", "[REDACTED]")]
    [InlineData("key sk-" + "abcdefghijklmnop1234 end", "key [REDACTED] end")]
    [InlineData("id AKIA" + "IOSFODNN7EXAMPLE end", "id [REDACTED] end")]
    [InlineData("-----BEGIN RSA " + "PRIVATE KEY-----\nMIIE\n-----END RSA PRIVATE KEY-----", "[REDACTED]")]
    [InlineData("DB_PASSWORD=" + "hunter22", "DB_PASSWORD=[REDACTED]")]
    [InlineData("test DB_PASSWORD=test", "test DB_PASSWORD=[REDACTED]")]
    [InlineData("aws_secret_access_key = " + "wJalrXUtnFEMI", "aws_secret_access_key = [REDACTED]")]
    [InlineData("x-api-key: " + "abcd1234", "x-api-key: [REDACTED]")]
    [InlineData("f(token=" + "abc1)", "f(token=[REDACTED])")]
    [InlineData("export CONTEXT7_API_KEY=" + Context7Key, "export CONTEXT7_API_KEY=[REDACTED]")]
    [InlineData("{\"env\":{\"CONTEXT7_API_KEY\":\"" + Context7Key + "\"}}", "{\"env\":{\"CONTEXT7_API_KEY\":\"[REDACTED]\"}}")]
    [InlineData("Authorization: Bearer " + Context7Key, "Authorization: Bearer [REDACTED]")]
    [InlineData("bare " + Context7Key + " here", "bare [REDACTED] here")]
    public void Each_credential_format_is_masked_once(string text, string expected)
    {
        var (masked, count) = Redact(text);

        Assert.Equal(expected, masked);
        Assert.Equal(1, count);
    }

    [Fact]
    public void Realistic_pem_private_key_block_is_masked()
    {
        var body = string.Concat(Enumerable.Repeat("MIIEpAIBAAKCAQEA7v1b", 6));
        var text = "-----BEGIN RSA PRIVATE KEY-----\n" + body + "\n-----END RSA PRIVATE KEY-----";

        var (masked, count) = Redact(text);

        Assert.Equal("[REDACTED]", masked);
        Assert.Equal(1, count);
    }

    [Fact]
    public void Multi_line_pem_preserves_surrounding_text()
    {
        var text = "before line\n-----BEGIN RSA " + "PRIVATE KEY-----\nMIIE\n-----END RSA PRIVATE KEY-----\nafter line";

        var (masked, count) = Redact(text);

        Assert.Equal("before line\n[REDACTED]\nafter line", masked);
        Assert.Equal(1, count);
    }

    [Fact]
    public void Unclosed_pem_does_not_mask_later_fields()
    {
        var result = SecretRedactor.Default.Redact(
        [
            "before\n-----BEGIN RSA " + "PRIVATE KEY-----\nMIIE",
            "later field line",
            "DB_PASSWORD=" + "hunter22",
        ]);

        Assert.Equal("before\n[REDACTED]", result.Texts[0]);
        Assert.Equal("later field line", result.Texts[1]);
        Assert.Equal("DB_PASSWORD=[REDACTED]", result.Texts[2]);
        Assert.Equal([1, 0, 1], result.Counts);
    }

    [Theory]
    [InlineData("Use Bearer authentication and a basic understanding of OAuth.")]
    [InlineData("token: string")]
    [InlineData("apiKey: process.env.API_KEY")]
    [InlineData("api_key: ${API_KEY}")]
    [InlineData("token: xxxx1234")]
    [InlineData("password=<your-password>")]
    [InlineData("max_tokens=4096")]
    [InlineData("commit e3b0c44298fc1c149afbf4c8996fb92427ae41e4")]
    [InlineData("remote git@github.com:org/repo.git")]
    public void Prose_code_and_ordinary_ids_are_left_alone(string text)
    {
        var (masked, count) = Redact(text);

        Assert.Equal(text, masked);
        Assert.Equal(0, count);
    }

    [Theory]
    [InlineData("Authorization: Bearer [REDACTED]")]
    [InlineData("DB_PASSWORD=[REDACTED]")]
    [InlineData("aws_secret_access_key = [REDACTED]")]
    [InlineData("f(token=[REDACTED])")]
    [InlineData("https://[REDACTED]@host.example/x")]
    [InlineData("[REDACTED]")]
    public void Already_masked_text_is_unchanged(string text)
    {
        var (masked, count) = Redact(text);

        Assert.Equal(text, masked);
        Assert.Equal(0, count);
    }

    [Fact]
    public void Batch_scan_maps_findings_back_to_the_matching_field_and_line()
    {
        var texts = new[]
        {
            "first line\nAuthorization: Bearer " + "abc123def456ghi" + "\nlast line",
            "plain hunter22 text",
            "DB_PASSWORD=" + "hunter22",
            "",
        };

        var result = SecretRedactor.Default.Redact(texts);

        Assert.Equal(
            "first line\nAuthorization: Bearer [REDACTED]\nlast line",
            result.Texts[0]);
        Assert.Equal("plain hunter22 text", result.Texts[1]);
        Assert.Equal("DB_PASSWORD=[REDACTED]", result.Texts[2]);
        Assert.Equal("", result.Texts[3]);
        Assert.Equal([1, 0, 1, 0], result.Counts);
        Assert.Equal(2, result.Total);
    }

    [Fact]
    public void Secrets_are_masked_across_unicode_emoji_and_crlf_lines()
    {
        var text = "中文前缀 😀 Authorization: Bearer " + "abc123def456ghi" + " 结尾\r\n"
            + "第二行 DB_PASSWORD=" + "hunter22" + "\r\n"
            + "tail";

        var (masked, count) = Redact(text);

        Assert.Equal(
            "中文前缀 😀 Authorization: Bearer [REDACTED] 结尾\r\n第二行 DB_PASSWORD=[REDACTED]\r\ntail",
            masked);
        Assert.Equal(2, count);
    }

    [Fact]
    public void Encoded_secrets_are_masked_without_leaving_plaintext()
    {
        var base64Line = "encoded: Rk9PX0FQSV9LRVk9OWZLMm1aN3BRNHZSOHNUMXdYM3lBNmJDMGRFNWdIMmpLOGxN";
        var percentLine = "url: https%3A%2F%2Fexample.com%2F%3Fapi_key%3D%39fK2mZ7pQ4vR8sT1wX3yA6bC0dE5gH2jK8lM";

        var result = SecretRedactor.Default.Redact([base64Line, percentLine]);

        Assert.Equal("[REDACTED]", result.Texts[0]);
        Assert.Equal("[REDACTED]", result.Texts[1]);
        Assert.Equal([1, 1], result.Counts);
        Assert.DoesNotContain("9fK2mZ7pQ4vR8sT1wX3yA6bC0dE5gH2jK8lM", string.Join('\n', result.Texts), StringComparison.Ordinal);
        Assert.DoesNotContain("FOO_API_KEY", string.Join('\n', result.Texts), StringComparison.Ordinal);
    }

    [Fact]
    public void Empty_batch_and_empty_fields_are_unchanged()
    {
        var empty = SecretRedactor.Default.Redact([]);
        var fields = SecretRedactor.Default.Redact(["", "plain"]);

        Assert.Empty(empty.Texts);
        Assert.Empty(empty.Counts);
        Assert.Equal(["", "plain"], fields.Texts);
        Assert.Equal([0, 0], fields.Counts);
    }

    [Fact]
    public void Invalid_local_rules_fail_instead_of_passing_text_through()
    {
        var broken = new SecretRedactor("[[rules]\nid = ");

        Assert.ThrowsAny<Exception>(() => broken.Redact(["DB_PASSWORD=hunter22"]));
    }

    [Fact]
    public void Large_batch_masks_all_fields_in_one_pass()
    {
        var texts = Enumerable.Range(0, 100)
            .Select(i => $"entry {i} " + new string('x', i % 40) + "\n中文说明 Authorization: Bearer " + $"abc123def456ghi{i:D2}")
            .ToArray();

        var result = SecretRedactor.Default.Redact(texts);

        Assert.Equal(100, result.Total);
        Assert.All(result.Texts, text => Assert.DoesNotContain("abc123def456ghi", text, StringComparison.Ordinal));
        Assert.All(result.Counts, count => Assert.Equal(1, count));
    }
}
