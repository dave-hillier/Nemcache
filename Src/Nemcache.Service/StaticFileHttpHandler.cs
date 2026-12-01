using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;

namespace Nemcache.Service
{
    class StaticFileHttpHandler : HttpHandlerBase
    {
        private readonly string _rootDirectory;
        private readonly Dictionary<string, string> _contentTypes;

        public StaticFileHttpHandler(string rootDirectory, IReadOnlyDictionary<string, string> contentTypes)
        {
            _rootDirectory = rootDirectory;
            // Accept keys with or without the leading dot and match extensions case-insensitively.
            _contentTypes = contentTypes.ToDictionary(
                kvp => kvp.Key.StartsWith('.') ? kvp.Key : "." + kvp.Key,
                kvp => kvp.Value,
                StringComparer.OrdinalIgnoreCase);
        }

        public override async Task Get(HttpListenerContext httpContext, params string[] matches)
        {
            var relativePath = matches[0];
            var fullRoot = Path.GetFullPath(_rootDirectory);
            var combined = Path.GetFullPath(Path.Combine(fullRoot, relativePath));

            if (!combined.StartsWith(fullRoot, StringComparison.Ordinal))
            {
                httpContext.Response.StatusCode = 404;
                httpContext.Response.Close();
                return;
            }

            if (!File.Exists(combined))
            {
                httpContext.Response.StatusCode = 404;
                httpContext.Response.Close();
                return;
            }

            var extension = Path.GetExtension(combined);
            if (!_contentTypes.TryGetValue(extension, out var contentType))
            {
                httpContext.Response.StatusCode = 403;
                httpContext.Response.Close();
                return;
            }

            var bytes = await File.ReadAllBytesAsync(combined);
            httpContext.Response.ContentType = contentType;
            httpContext.Response.StatusCode = 200;
            await httpContext.Response.OutputStream.WriteAsync(bytes, 0, bytes.Length);
            httpContext.Response.Close();
        }
    }
}
