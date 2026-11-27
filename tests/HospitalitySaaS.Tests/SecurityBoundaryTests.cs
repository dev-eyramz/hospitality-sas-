using System.Net;
using HospitalitySaaS.Application.Files;
using HospitalitySaaS.Infrastructure.Outbox;
using Xunit;

namespace HospitalitySaaS.Tests;

public sealed class SecurityBoundaryTests
{
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("10.2.3.4")]
    [InlineData("172.16.0.1")]
    [InlineData("192.168.1.1")]
    [InlineData("169.254.169.254")]
    [InlineData("100.64.0.1")]
    [InlineData("192.0.2.10")]
    [InlineData("::1")]
    [InlineData("fc00::1")]
    [InlineData("fe80::1")]
    [InlineData("2001:db8::1")]
    public void WebhookPolicyRejectsNonPublicAddresses(string value)
    {
        Assert.False(WebhookDestinationPolicy.IsPublicAddress(IPAddress.Parse(value)));
    }

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("2606:4700:4700::1111")]
    public void WebhookPolicyAllowsPublicAddresses(string value)
    {
        Assert.True(WebhookDestinationPolicy.IsPublicAddress(IPAddress.Parse(value)));
    }

    [Theory]
    [InlineData("http://hooks.example.com/events")]
    [InlineData("https://127.0.0.1/events")]
    [InlineData("https://user:password@hooks.example.com/events")]
    public void WebhookPolicyRejectsUnsafeUrls(string value)
    {
        Assert.False(WebhookDestinationPolicy.TryParseHttpsUri(value, out _));
    }

    [Theory]
    [InlineData("image/png", new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })]
    [InlineData("image/gif", new byte[] { 0x47, 0x49, 0x46, 0x38, 0x39, 0x61 })]
    [InlineData("application/pdf", new byte[] { 0x25, 0x50, 0x44, 0x46, 0x2D })]
    public void FileSignatureAllowsMatchingTypes(string contentType, byte[] signature)
    {
        Assert.True(FileContentSignatureValidator.Matches(contentType, signature));
    }

    [Fact]
    public void FileSignatureRejectsHtmlDisguisedAsImage()
    {
        Assert.False(FileContentSignatureValidator.Matches("image/png", "<html>"u8));
    }
}
