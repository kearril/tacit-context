using System.Text.RegularExpressions;
using TacitContext.Core.Decisions;
using TacitContext.Core.Transcripts;

namespace TacitContext.Core.Tests;

// Token-shaped literals are split so repository secret scanners do not flag the fixtures themselves.
public sealed class CredentialCheckTests
{
    [Theory]
    [InlineData("key sk-" + "proj-abcdefghijklmnopqrstuv", "API key")]
    [InlineData("token ghp_" + "abcdefghijklmnopqrstuvwxyz0123456789", "GitHub token")]
    [InlineData("id AKIA" + "IOSFODNN7EXAMPLE here", "AWS access key")]
    [InlineData("slack xoxb-" + "1234567890-abcdefghij", "service token")]
    [InlineData("jwt eyJ" + "hbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.abcdefghijk123", "JWT")]
    [InlineData("-----BEGIN OPENSSH " + "PRIVATE KEY-----", "private key")]
    [InlineData("dsn postgres://admin:" + "hunter2pass@db.example.com/app", "credentials in a URL")]
    [InlineData("Authorization: Bearer " + "abc123def456", "bearer token")]
    [InlineData("password=" + "hunter2", "password")]
    [InlineData("DB_TOKEN: " + "abc123xyz", "assigned secret")]
    [InlineData("blob QWxhZGRpbjpvcGVuIHNlc2FtZQ0123ABCdefGHIjklMNO", "long base64 value")]
    public void Each_credential_format_is_reported_once_with_its_kind(string text, string kind)
    {
        var found = CredentialCheck.Find([new WrittenText("persona.md", text)]);

        var finding = Assert.Single(found);
        Assert.StartsWith($"Possible {kind} in persona.md: ", finding, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("password=<your-password>")]
    [InlineData("api_key: ${API_KEY}")]
    [InlineData("token: xxxx1234")]
    [InlineData("max_tokens=4096000")]
    [InlineData("commit e3b0c44298fc1c149afbf4c8996fb92427ae41e4")]
    [InlineData("Use Bearer authentication for the API.")]
    [InlineData("clone https://user@example.com/repo.git")]
    public void Placeholders_and_ordinary_technical_text_pass(string text)
    {
        Assert.Empty(CredentialCheck.Find([new WrittenText("persona.md", text)]));
    }

    [Fact]
    public void Regex_timeout_reports_a_timeout_finding_for_that_kind()
    {
        var slow = new Regex(@"(a+)+$", RegexOptions.None, TimeSpan.FromMilliseconds(10));
        var input = new string('a', 40) + "!";

        var found = CredentialCheck.Scan(
            input,
            [("slow rule", slow)],
            (kind, value) => $"{kind}:{value}",
            kind => $"timeout:{kind}");

        Assert.Equal(["timeout:slow rule"], found);
    }
}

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
