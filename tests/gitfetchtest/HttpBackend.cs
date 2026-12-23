////////////////////////////////////////////////////////////////////////////
//
// GitReader - Lightweight Git local repository traversal library.
// Copyright (c) Kouji Matsui (@kozy_kekyo, @kekyo@mi.kekyo.net)
//
// Licensed under Apache-v2: https://opensource.org/licenses/Apache-2.0
//
////////////////////////////////////////////////////////////////////////////

// Loopback-only CGI adapter for the official Git server used by verify.sh.
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography.X509Certificates;

using var cert = X509Certificate2.CreateFromPemFile("cert.pem", "key.pem");
var builder = WebApplication.CreateBuilder();
builder.WebHost.ConfigureKestrel(server =>
{
    server.Listen(IPAddress.Loopback, 0);
    server.Listen(IPAddress.Loopback, 0, endpoint => endpoint.UseHttps(cert));
});
var app = builder.Build();
app.Run(async context =>
{
    var request = context.Request;
    var path = request.Path.Value!;
    if (!System.Text.RegularExpressions.Regex.IsMatch(path, @"^/[a-z0-9-]+/(info/refs|git-upload-pack)$"))
    {
        context.Response.StatusCode = 404;
        return;
    }

    var start = new ProcessStartInfo("git", "http-backend")
    {
        UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true
    };
    start.Environment["GIT_PROJECT_ROOT"] = Path.GetFullPath("repos");
    start.Environment["GIT_HTTP_EXPORT_ALL"] = "1";
    start.Environment["HTTP_GIT_PROTOCOL"] = request.Headers["Git-Protocol"];
    start.Environment["REQUEST_METHOD"] = request.Method;
    start.Environment["PATH_INFO"] = path;
    start.Environment["QUERY_STRING"] = request.QueryString.Value?.TrimStart('?');
    start.Environment["CONTENT_TYPE"] = request.ContentType;
    start.Environment["CONTENT_LENGTH"] = request.ContentLength?.ToString();
    using var process = Process.Start(start)!;
    await request.Body.CopyToAsync(process.StandardInput.BaseStream);
    process.StandardInput.Close();
    var output = process.StandardOutput.BaseStream;
    var headers = new System.Text.StringBuilder();
    while (output.ReadByte() is var b && b >= 0)
    {
        headers.Append((char)b);
        if (headers.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
            break;
    }
    foreach (var line in headers.ToString().Split("\r\n"))
    {
        if (line.StartsWith("Content-Type: "))
            context.Response.ContentType = line.Substring(14);
        if (line.StartsWith("Status: "))
            context.Response.StatusCode = int.Parse(line.Substring(8, 3));
    }
    await output.CopyToAsync(context.Response.Body);
    await process.WaitForExitAsync();
    if (process.ExitCode != 0)
        throw new InvalidDataException("Git HTTP backend failed.");
});
await app.StartAsync();
File.WriteAllLines("addresses", app.Urls);
await app.WaitForShutdownAsync();
