using System.Text.RegularExpressions;
using TacitContext.Core.Transcripts;

namespace TacitContext.Core.Tests;

// Token-shaped literals are split so repository secret scanners do not flag the fixtures themselves.
public sealed class RedactionTests
{
    [Theory]
    [InlineData("Authorization: Bearer " + "abc123def456ghi", "Authorization: Bearer [REDACTED]")]
    [InlineData("Basic " + "dXNlcjpwYXNzd29yZDEyMzQ1Njc4", "Basic [REDACTED]")]
    [InlineData("https://admin:" + "p@ss@w0rd@host.example/x", "https://[REDACTED]@host.example/x")]
    [InlineData("eyJ" + "hbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.abcdefghijk123", "[REDACTED]")]
    [InlineData("key sk-" + "abcdefghijklmnop1234 end", "key [REDACTED] end")]
    [InlineData("id AKIA" + "IOSFODNN7EXAMPLE end", "id [REDACTED] end")]
    [InlineData("-----BEGIN RSA " + "PRIVATE KEY-----\nMIIE\n-----END RSA PRIVATE KEY-----", "[REDACTED]")]
    [InlineData("DB_PASSWORD=" + "hunter22", "DB_PASSWORD=[REDACTED]")]
    [InlineData("aws_secret_access_key = " + "wJalrXUtnFEMI", "aws_secret_access_key = [REDACTED]")]
    [InlineData("x-api-key: " + "abcd1234", "x-api-key: [REDACTED]")]
    [InlineData("f(token=" + "abc1)", "f(token=[REDACTED])")]
    public void Each_credential_format_is_masked_once(string text, string expected)
    {
        var count = 0;

        Assert.Equal(expected, Redaction.Apply(text, ref count));
        Assert.Equal(1, count);
    }

    [Theory]
    [InlineData("Use Bearer authentication and a basic understanding of OAuth.")]
    [InlineData("token: string")]
    [InlineData("apiKey: process.env.API_KEY")]
    [InlineData("max_tokens=4096")]
    [InlineData("commit e3b0c44298fc1c149afbf4c8996fb92427ae41e4")]
    [InlineData("remote git@github.com:org/repo.git")]
    public void Prose_code_and_ordinary_ids_are_left_alone(string text)
    {
        var count = 0;

        Assert.Equal(text, Redaction.Apply(text, ref count));
        Assert.Equal(0, count);
    }

    [Fact]
    public void Regex_timeout_masks_the_text_and_counts_a_hit()
    {
        var slow = new Regex(@"(a+)+$", RegexOptions.None, TimeSpan.FromMilliseconds(10));
        var input = new string('a', 40) + "!";
        var count = 0;

        var redacted = Redaction.Apply(input, ref count, slow);

        Assert.Equal(Redaction.Mask, redacted);
        Assert.Equal(1, count);
    }
}
