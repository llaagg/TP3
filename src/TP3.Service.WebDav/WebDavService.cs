using TP3.Interfaces;
using TP3.Messages;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Xml.Linq;
using TP3.Protocol.Base;

namespace TP3.Service.WebDav;

public class WebDavService : BaseDirectoryNode, IService, IServiceConfigDefaults
{
    private const string DefaultPrefix = "http://localhost:19080/";
    private const string AllowedMethods = "OPTIONS, PROPFIND, GET, HEAD, PUT";
    private readonly HttpListener listener = new();
    private CancellationTokenSource? cts;
    private Task? acceptLoopTask;
    private INode? root;
    private readonly string prefix;
    private readonly ITP3Logger? logger;
    private bool autoMount;
    private string driveLetter = "T:";
    private string linuxMountPath = "~/tp3";
    private bool mountedByService;
    private LinuxWebDavMount? linuxMount;

    public IReadOnlyDictionary<string, string> DefaultConfigFiles { get; } =
        new Dictionary<string, string>
        {
            ["settings.conf"] = $"# Restart to apply changes.{Environment.NewLine}automount=true{Environment.NewLine}linux-mount-path=~/tp3{Environment.NewLine}windows-drive=T:{Environment.NewLine}"
        };

    public WebDavService(string? prefix = null, ITP3Logger? logger = null) : base("webdav")
    {
        this.prefix = NormalizePrefix(prefix ?? DefaultPrefix);
        this.logger = logger;
    }

    public void Dispose()
    {
        try
        {
            this.Stop().GetAwaiter().GetResult();
        }
        finally
        {
            this.listener.Close();
            this.cts?.Dispose();
        }
    }

    public async Task Init(IAgent me)
    {
        await this.EnsureDefaultsAsync(me);
        var configuration = me.Configuration
            ?? throw new InvalidOperationException("WebDAV configuration is unavailable.");
        var settings = ServiceSettings.Parse(await configuration.ReadTextAsync(Name, "settings.conf"),
            "automount", "linux-mount-path", "windows-drive");
        if (!settings.TryGetValue("automount", out var enabled) || !bool.TryParse(enabled, out this.autoMount))
            throw new InvalidDataException("WebDAV configuration requires a valid automount setting.");
        this.linuxMountPath = settings.GetValueOrDefault("linux-mount-path", "~/tp3");
        this.driveLetter = NormalizeDriveLetter(settings.GetValueOrDefault("windows-drive", "T:"));
        this.root = me.GetTrunk();

        if (!this.listener.Prefixes.Contains(this.prefix, StringComparer.OrdinalIgnoreCase))
        {
            this.listener.Prefixes.Add(this.prefix);
        }
    }

    public async Task Start()
    {
        if (this.root is null)
        {
            throw new InvalidOperationException("WebDavService was not initialized.");
        }

        if (this.listener.IsListening)
        {
            return;
        }

        this.cts = new CancellationTokenSource();
        this.listener.Start();
        this.acceptLoopTask = Task.Run(() => this.AcceptLoop(this.cts.Token));

        try
        {
            if (this.autoMount && OperatingSystem.IsWindows())
                this.MountWindowsDrive();
            else if (this.autoMount && OperatingSystem.IsLinux())
            {
                this.linuxMount = new LinuxWebDavMount(this.prefix, this.linuxMountPath, this.logger);
                await this.linuxMount.StartAsync().ConfigureAwait(false);
            }
        }
        catch
        {
            await this.Stop().ConfigureAwait(false);
            throw;
        }
    }

    public async Task Stop()
    {
        if (!this.listener.IsListening)
        {
            return;
        }

        try
        {
            if (this.linuxMount is not null)
                await this.linuxMount.StopAsync().ConfigureAwait(false);
            this.UnmountWindowsDrive();
        }
        finally
        {
            this.linuxMount = null;
            this.cts?.Cancel();
            this.listener.Stop();
            if (this.acceptLoopTask is not null)
                await this.acceptLoopTask.ConfigureAwait(false);
            this.acceptLoopTask = null;
            this.cts?.Dispose();
            this.cts = null;
        }
    }

    private void MountWindowsDrive()
    {
        if (this.mountedByService)
        {
            return;
        }

        if (!TryBuildWindowsUncPath(this.prefix, out var uncPath))
        {
            throw new InvalidOperationException("Cannot construct a Windows WebDAV path from the listener prefix.");
        }

        var exitCode = RunProcess("net", $"use {this.driveLetter} \"{uncPath}\" /persistent:no");
        if (exitCode != 0)
            throw new InvalidOperationException($"Failed to mount WebDAV drive {this.driveLetter}: net use exited with code {exitCode}.");
        this.mountedByService = true;
    }

    private void UnmountWindowsDrive()
    {
        if (!this.mountedByService)
        {
            return;
        }

        var exitCode = RunProcess("net", $"use {this.driveLetter} /delete /y");
        if (exitCode != 0)
            throw new InvalidOperationException($"Failed to unmount WebDAV drive {this.driveLetter}: net use exited with code {exitCode}.");
        this.mountedByService = false;
    }

    private static int RunProcess(string fileName, string args)
    {
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = args,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        process.Start();
        process.WaitForExit();
        return process.ExitCode;
    }

    private static bool TryBuildWindowsUncPath(string listenerPrefix, out string uncPath)
    {
        uncPath = string.Empty;
        if (!Uri.TryCreate(listenerPrefix, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (!uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            && !uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var hostPart = uri.Host;
        if (uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            hostPart += "@SSL";
        }

        var defaultPort = uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ? 443 : 80;
        if (uri.Port != defaultPort)
        {
            hostPart += "@" + uri.Port;
        }

        var nodeSegments = uri.AbsolutePath
            .Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(Uri.UnescapeDataString)
            .ToArray();

        var basePath = @$"\\{hostPart}\DavWWWRoot";
        uncPath = nodeSegments.Length == 0
            ? basePath
            : basePath + "\\" + string.Join("\\", nodeSegments);

        return true;
    }

    private static string NormalizeDriveLetter(string configured)
    {
        var trimmed = configured.Trim();
        if (trimmed.Length == 1 && char.IsLetter(trimmed[0]))
        {
            return char.ToUpperInvariant(trimmed[0]) + ":";
        }

        if (trimmed.Length == 2 && char.IsLetter(trimmed[0]) && trimmed[1] == ':')
        {
            return char.ToUpperInvariant(trimmed[0]) + ":";
        }

        throw new InvalidDataException("WebDAV windows-drive must be a drive letter such as T:.");
    }

    private async Task AcceptLoop(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            HttpListenerContext? context = null;
            try
            {
                context = await this.listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (HttpListenerException)
            {
                if (!this.listener.IsListening)
                {
                    break;
                }

                continue;
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            _ = Task.Run(() => this.HandleRequest(context), cancellationToken);
        }
    }

    private async Task HandleRequest(HttpListenerContext context)
    {
        var request = context.Request;
        var response = context.Response;
        if (request.RemoteEndPoint is not { Address: var remoteAddress } ||
            !IPAddress.IsLoopback(remoteAddress.IsIPv4MappedToIPv6 ? remoteAddress.MapToIPv4() : remoteAddress))
        {
            response.StatusCode = (int)HttpStatusCode.Forbidden;
            response.Close();
            return;
        }
        response.Headers["DAV"] = "1";
        response.Headers["MS-Author-Via"] = "DAV";

        try
        {
            switch (request.HttpMethod.ToUpperInvariant())
            {
                case "OPTIONS":
                    HandleOptions(response);
                    break;
                case "PROPFIND":
                    await this.HandlePropFind(request, response).ConfigureAwait(false);
                    break;
                case "GET":
                case "HEAD":
                    await this.HandleGetOrHead(request, response).ConfigureAwait(false);
                    break;
                case "PUT":
                    await this.HandlePut(request, response).ConfigureAwait(false);
                    break;
                default:
                    response.StatusCode = (int)HttpStatusCode.MethodNotAllowed;
                    response.Headers["Allow"] = AllowedMethods;
                    break;
            }
        }
        catch
        {
            response.StatusCode = (int)HttpStatusCode.InternalServerError;
        }
        finally
        {
            response.OutputStream.Close();
        }
    }

    private async Task HandlePut(HttpListenerRequest request, HttpListenerResponse response)
    {
        if (this.root is null)
        {
            response.StatusCode = (int)HttpStatusCode.ServiceUnavailable;
            return;
        }

        var path = request.Url?.AbsolutePath ?? "/";
        if (!TryResolveNode(this.root, path, out var node))
        {
            response.StatusCode = (int)HttpStatusCode.NotFound;
            return;
        }

        if (node.NodeType == NodeType.Directory)
        {
            response.StatusCode = (int)HttpStatusCode.NotAcceptable;
            return;
        }

        var stream = await node.Get().ConfigureAwait(false);
        if (stream is null)
        {
            response.StatusCode = (int)HttpStatusCode.NotFound;
            return;
        }

        try
        {
            await stream.Open().ConfigureAwait(false);

            await WriteToNode(request.InputStream, stream).ConfigureAwait(false);
        }
        finally
        {
            stream.Close();
        }

        response.StatusCode = (int)HttpStatusCode.NoContent;
        response.ContentLength64 = 0;
    }

    private async Task WriteToNode(Stream inputStream, ITP3DataStream stream)
    {
        ulong offset = 0;

        var buffer = new byte[16 * 1024];
        while (true)
        {
            var bytesRead = await inputStream.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
            if (bytesRead == 0)
            {
                break;
            }

            var chunk = new byte[bytesRead];
            Array.Copy(buffer, chunk, bytesRead);

            await stream.Write(offset, chunk).ConfigureAwait(false);
            offset += (ulong)bytesRead;
        }
    }

    private static void HandleOptions(HttpListenerResponse response)
    {
        response.StatusCode = (int)HttpStatusCode.OK;
        response.Headers["Allow"] = AllowedMethods;
    }

    private async Task HandleGetOrHead(HttpListenerRequest request, HttpListenerResponse response)
    {
        if (this.root is null)
        {
            response.StatusCode = (int)HttpStatusCode.ServiceUnavailable;
            return;
        }

        var path = request.Url?.AbsolutePath ?? "/";
        if (!TryResolveNode(this.root, path, out var node))
        {
            response.StatusCode = (int)HttpStatusCode.NotFound;
            return;
        }

        if (node.NodeType == NodeType.Directory)
        {
            response.StatusCode = (int)HttpStatusCode.OK;
            response.ContentType = "text/html; charset=utf-8";

            if (request.HttpMethod.Equals("HEAD", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var html = BuildDirectoryListingHtml(path, node);
            var bytes = Encoding.UTF8.GetBytes(html);
            response.ContentLength64 = bytes.Length;
            await response.OutputStream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
            return;
        }

        var contentLength = (long)node.Length;
        await using var buffer = new MemoryStream();
        var stream = await node.Get().ConfigureAwait(false);
        if (stream is null)
        {
            response.StatusCode = (int)HttpStatusCode.NotFound;
            return;
        }

        try
        {
            await stream.Open().ConfigureAwait(false);

            contentLength = await ReadFromNode(contentLength, buffer, stream).ConfigureAwait(false);
        }
        finally
        {
            stream.Close();
        }
        response.StatusCode = (int)HttpStatusCode.OK;
        response.ContentType = "application/octet-stream";
        response.ContentLength64 = contentLength;

        if (request.HttpMethod.Equals("HEAD", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        buffer.Position = 0;
        await buffer.CopyToAsync(response.OutputStream).ConfigureAwait(false);
    }

    private static async Task<long> ReadFromNode(long contentLength, MemoryStream buffer, ITP3DataStream stream)
    {
        ulong offset = 0;

        while (true)
        {
            var chunk = await stream.Read(offset, 16 * 1024).ConfigureAwait(false);
            if (chunk.Length == 0)
            {
                break;
            }

            await buffer.WriteAsync(chunk, 0, chunk.Length).ConfigureAwait(false);
            offset += (ulong)chunk.Length;
        }

        if (contentLength == 0)
        {
            contentLength = buffer.Length;
        }


        return contentLength;
    }

    private async Task HandlePropFind(HttpListenerRequest request, HttpListenerResponse response)
    {
        if (this.root is null)
        {
            response.StatusCode = (int)HttpStatusCode.ServiceUnavailable;
            return;
        }

        var path = request.Url?.AbsolutePath ?? "/";
        if (!TryResolveNode(this.root, path, out var node))
        {
            response.StatusCode = (int)HttpStatusCode.NotFound;
            return;
        }

        var depth = ParseDepth(request.Headers["Depth"]);
        var nodes = EnumerateNodes(path, node, depth).ToList();

        var doc = BuildMultistatusXml(nodes);
        var payload = Encoding.UTF8.GetBytes(doc.Declaration + doc.ToString(SaveOptions.DisableFormatting));

        response.StatusCode = 207;
        response.ContentType = "application/xml; charset=utf-8";
        response.ContentLength64 = payload.Length;
        await response.OutputStream.WriteAsync(payload, 0, payload.Length).ConfigureAwait(false);
    }

    private static int ParseDepth(string? depthHeader)
    {
        if (string.IsNullOrWhiteSpace(depthHeader))
        {
            return 1;
        }

        if (depthHeader.Equals("0", StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        if (depthHeader.Equals("1", StringComparison.OrdinalIgnoreCase))
        {
            return 1;
        }

        if (depthHeader.Equals("infinity", StringComparison.OrdinalIgnoreCase))
        {
            return int.MaxValue;
        }

        return 1;
    }

    private static bool TryResolveNode(INode root, string absolutePath, out INode node)
    {
        var segments = SplitPathSegments(absolutePath);
        var current = root;

        foreach (var segment in segments)
        {
            var next = current.Children?.FirstOrDefault(child =>
                string.Equals(child.Name, segment, StringComparison.OrdinalIgnoreCase)
                || string.Equals(NormalizeClientNodeName(child.Name), segment, StringComparison.OrdinalIgnoreCase));

            if (next is null)
            {
                node = root;
                return false;
            }

            current = next;
        }

        node = current;
        return true;
    }

    private static IEnumerable<string> SplitPathSegments(string absolutePath)
    {
        return absolutePath
            .Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(Uri.UnescapeDataString);
    }

    private static IEnumerable<(string href, INode node)> EnumerateNodes(string requestPath, INode rootNode, int depth)
    {
        var normalizedRequestPath = EnsureStartsWithSlash(requestPath);
        var queue = new Queue<(string href, INode node, int level)>();
        queue.Enqueue((normalizedRequestPath, rootNode, 0));

        while (queue.Count > 0)
        {
            var item = queue.Dequeue();
            yield return (item.href, item.node);

            if (item.level >= depth || item.node.NodeType != NodeType.Directory)
            {
                continue;
            }

            foreach (var child in item.node.Children ?? Array.Empty<INode>())
            {
                var childHref = CombinePath(item.href, child.Name);
                queue.Enqueue((childHref, child, item.level + 1));
            }
        }
    }

    private static XDocument BuildMultistatusXml(IEnumerable<(string href, INode node)> nodes)
    {
        XNamespace dav = "DAV:";
        var responses = new List<XElement>();

        foreach (var item in nodes)
        {
            var isDirectory = item.node.NodeType == NodeType.Directory;

            var resourceType = isDirectory
                ? new XElement(dav + "resourcetype", new XElement(dav + "collection"))
                : new XElement(dav + "resourcetype");

            var href = isDirectory ? EnsureEndsWithSlash(item.href) : item.href;

            var nodeName = NormalizeClientNodeName(item.node.Name);


            var propElements = new List<XElement>
            {
                new XElement(dav + "displayname", nodeName),
                resourceType,
                new XElement(dav + "getcontenttype", isDirectory ? "httpd/unix-directory" : "application/octet-stream")
            };

            if (!isDirectory)
            {
                propElements.Add(new XElement(dav + "getcontentlength", item.node.Length.ToString()));
            }

            responses.Add(new XElement(
                dav + "response",
                new XElement(dav + "href", href),
                new XElement(
                    dav + "propstat",
                    new XElement(
                        dav + "prop",
                        propElements
                    ),
                    new XElement(dav + "status", "HTTP/1.1 200 OK")
                )
            ));
        }

        return new XDocument(
            new XDeclaration("1.0", "utf-8", "yes"),
            new XElement(dav + "multistatus", responses)
        );
    }

    private static string BuildDirectoryListingHtml(string absolutePath, INode directory)
    {
        var title = WebUtility.HtmlEncode(absolutePath);
        var sb = new StringBuilder();

        sb.Append("<!DOCTYPE html><html><head><meta charset=\"utf-8\"/><title>")
            .Append(title)
            .Append("</title></head><body><h1>INode Browser: ")
            .Append(title)
            .Append("</h1><ul>");

        if (!absolutePath.Equals("/", StringComparison.Ordinal))
        {
            sb.Append("<li><a href=\"")
                .Append(WebUtility.HtmlEncode(ParentPathOf(absolutePath)))
                .Append("\">..</a></li>");
        }

        foreach (var child in directory.Children ?? Array.Empty<INode>())
        {
            var href = CombinePath(absolutePath, child.Name);
            if (child.NodeType == NodeType.Directory)
            {
                href = EnsureEndsWithSlash(href);
            }

            sb.Append("<li><a href=\"")
                .Append(WebUtility.HtmlEncode(href))
                .Append("\">")
                .Append(WebUtility.HtmlEncode(child.Name))
                .Append(child.NodeType == NodeType.Directory ? "/" : string.Empty)
                .Append("</a></li>");
        }

        sb.Append("</ul></body></html>");
        return sb.ToString();
    }

    private static string ParentPathOf(string absolutePath)
    {
        var normalized = EnsureStartsWithSlash(absolutePath).TrimEnd('/');
        if (normalized.Length == 0)
        {
            return "/";
        }

        var lastSlash = normalized.LastIndexOf('/');
        if (lastSlash <= 0)
        {
            return "/";
        }

        return normalized.Substring(0, lastSlash + 1);
    }

    private static string CombinePath(string basePath, string nodeName)
    {
        var normalized = EnsureStartsWithSlash(basePath).TrimEnd('/');
        var escapedName = Uri.EscapeDataString(NormalizeClientNodeName(nodeName));

        if (normalized == string.Empty)
        {
            return "/" + escapedName;
        }

        return normalized + "/" + escapedName;
    }

    private static string NormalizeClientNodeName(string nodeName)
    {
        if (nodeName.Length > 2 && nodeName[1] == ':')
        {
            return nodeName[0] + "_drive";
        }

        return nodeName;
    }

    private static string EnsureStartsWithSlash(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "/";
        }

        return path.StartsWith('/') ? path : "/" + path;
    }

    private static string EnsureEndsWithSlash(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return "/";
        }

        return path.EndsWith('/') ? path : path + "/";
    }

    private static string NormalizePrefix(string configuredPrefix)
    {
        var prefix = configuredPrefix.Trim();
        if (!prefix.EndsWith('/'))
        {
            prefix += "/";
        }

        if (!Uri.TryCreate(prefix, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment) ||
            !(uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
              (IPAddress.TryParse(uri.Host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address))))
            throw new ArgumentException("WebDAV requires a localhost or loopback IP listener prefix.", nameof(configuredPrefix));

        return prefix;
    }
}
