using Microsoft.AspNetCore.Http;
using NUnit.Framework;
using RealistikOsu.Performance.Api;

namespace RealistikOsu.Performance.Tests
{
    public class PublicLimitTest
    {
        [TestCase(10, "X-Real-IP", true)]
        [TestCase(11, "X-Real-IP", false)]
        [TestCase(11, "cf-connecting-ip", false)]
        [TestCase(100, null, true)]
        public void OnlyRequestsFromOutsideAreLimited(int plays, string? header, bool allowed)
        {
            var request = new DefaultHttpContext().Request;
            if (header != null)
                request.Headers[header] = "1.2.3.4";

            Assert.That(PublicLimit.Allows(request, plays), Is.EqualTo(allowed));
        }
    }
}
