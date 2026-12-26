using System;
using System.Net.Http;

namespace BedrockLauncher.Downloaders
{
    internal static class SharedHttpClient
    {
        internal static HttpClient Instance { get; } = Create();

        private static HttpClient Create()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            client.DefaultRequestHeaders.UserAgent.TryParseAdd("BedrockLauncher");
            return client;
        }
    }
}
