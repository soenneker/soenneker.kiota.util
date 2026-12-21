using System;
using System.Collections.Generic;
using Soenneker.Utils.PooledStringBuilders;
using System.Threading;
using System.Threading.Tasks;
using Soenneker.Extensions.ValueTask;
using Soenneker.Kiota.Util.Abstract;
using Soenneker.Utils.Directory.Abstract;
using Soenneker.Utils.Process.Abstract;

namespace Soenneker.Kiota.Util;

public sealed class KiotaUtil : IKiotaUtil
{
    private readonly IDirectoryUtil _directoryUtil;
    private readonly IProcessUtil _processUtil;

    public KiotaUtil(IDirectoryUtil directoryUtil, IProcessUtil processUtil)
    {
        _directoryUtil = directoryUtil;
        _processUtil = processUtil;
    }

    public async ValueTask Generate(string fixedPath, string clientName, string libraryName, string targetDir, CancellationToken cancellationToken = default)
    {
        if (!IsIdentifier(clientName))
            throw new InvalidOperationException($"'{clientName}' is not a valid C# client class name.");

        if (!IsQualifiedIdentifier(libraryName))
            throw new InvalidOperationException($"'{libraryName}' is not a valid C# namespace.");

        await _directoryUtil.Create(targetDir, cancellationToken: cancellationToken)
                            .NoSync();

        string arguments = BuildArguments(fixedPath, clientName, libraryName);

        // Kiota can deadlock while building mutually referenced models in parallel.
        await _processUtil.Start("kiota", targetDir, arguments, waitForExit: true, timeout: TimeSpan.FromMinutes(15),
                              environmentalVars: new Dictionary<string, string> { ["DOTNET_PROCESSOR_COUNT"] = "1" }, cancellationToken: cancellationToken)
                          .NoSync();
    }

    public async ValueTask EnsureInstalled(CancellationToken cancellationToken = default)
    {
        await _processUtil.Start("dotnet", null, "tool update --global Microsoft.OpenApi.Kiota", waitForExit: true, cancellationToken: cancellationToken);
    }

    private static bool IsQualifiedIdentifier(string value)
    {
        ReadOnlySpan<char> remaining = value.AsSpan();

        while (!remaining.IsEmpty)
        {
            int separator = remaining.IndexOf('.');
            ReadOnlySpan<char> segment = separator < 0 ? remaining : remaining[..separator];

            if (!IsIdentifier(segment))
                return false;

            if (separator < 0)
                return true;

            remaining = remaining[(separator + 1)..];
        }

        return false;
    }

    private static bool IsIdentifier(string value) => IsIdentifier(value.AsSpan());

    private static bool IsIdentifier(ReadOnlySpan<char> value)
    {
        if (value.IsEmpty || !(char.IsLetter(value[0]) || value[0] == '_'))
            return false;

        for (var i = 1; i < value.Length; i++)
        {
            if (!(char.IsLetterOrDigit(value[i]) || value[i] == '_'))
                return false;
        }

        return true;
    }

    private static string BuildArguments(string fixedPath, string clientName, string libraryName)
    {
        // Both identifiers have already been validated. Only the input path can require escaping.
        if (!fixedPath.Contains('"') && !fixedPath.EndsWith('\\'))
            return $"generate -l CSharp -d \"{fixedPath}\" -o \"src/{libraryName}\" -c \"{clientName}\" -n \"{libraryName}\" --ebc --cc";

        using var result = new PooledStringBuilder(fixedPath.Length + clientName.Length + libraryName.Length * 2 + 64);
        result.Append("generate -l CSharp -d \"");
        var backslashes = 0;

        foreach (char character in fixedPath)
        {
            if (character == '\\')
            {
                backslashes++;
                continue;
            }

            if (character == '"')
            {
                result.Append('\\', backslashes * 2 + 1);
                result.Append('"');
            }
            else
            {
                result.Append('\\', backslashes);
                result.Append(character);
            }

            backslashes = 0;
        }

        result.Append('\\', backslashes * 2);
        result.Append("\" -o \"src/");
        result.Append(libraryName);
        result.Append("\" -c \"");
        result.Append(clientName);
        result.Append("\" -n \"");
        result.Append(libraryName);
        result.Append("\" --ebc --cc");
        return result.ToString();
    }
}
