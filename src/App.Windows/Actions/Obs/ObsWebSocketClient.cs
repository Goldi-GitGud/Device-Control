using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DeviceControl.App.Windows.Actions.Obs;

public sealed record ObsOperationResult<T>(
    bool IsSuccess,
    T? Value,
    string? ErrorMessage,
    string? Detail = null)
{
    public static ObsOperationResult<T> Ok(T value) => new(true, value, null, null);

    public static ObsOperationResult<T> Fail(string errorMessage, string? detail = null) =>
        new(false, default, errorMessage, detail);
}

public sealed record ObsConnectionSnapshot(
    string CurrentSceneName,
    IReadOnlyList<string> SceneNames);

public interface IObsSceneClient
{
    Task<ObsOperationResult<string>> GetCurrentSceneAsync(
        ObsPrivacySettings settings,
        string? password,
        CancellationToken cancellationToken);

    Task<ObsOperationResult<bool>> SetCurrentSceneAsync(
        ObsPrivacySettings settings,
        string? password,
        string sceneName,
        CancellationToken cancellationToken);

    Task<ObsOperationResult<ObsConnectionSnapshot>> TestConnectionAsync(
        ObsPrivacySettings settings,
        string? password,
        CancellationToken cancellationToken);

    Task<ObsOperationResult<bool>> GetVirtualCamStatusAsync(
        ObsPrivacySettings settings,
        string? password,
        CancellationToken cancellationToken);

    Task<ObsOperationResult<bool>> StopVirtualCamAsync(
        ObsPrivacySettings settings,
        string? password,
        CancellationToken cancellationToken);

    Task<ObsOperationResult<bool>> StartVirtualCamAsync(
        ObsPrivacySettings settings,
        string? password,
        CancellationToken cancellationToken);
}

public sealed class ObsWebSocketClient : IObsSceneClient
{
    private const int OpHello = 0;
    private const int OpIdentify = 1;
    private const int OpIdentified = 2;
    private const int OpRequest = 6;
    private const int OpRequestResponse = 7;
    private const int RpcVersion = 1;
    private const int AuthFailedCloseStatus = 4009;
    private const int MaxInboundMessageBytes = 1024 * 1024;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    internal static string ComputeAuthentication(string password, string salt, string challenge)
    {
        ArgumentNullException.ThrowIfNull(password);
        ArgumentNullException.ThrowIfNull(salt);
        ArgumentNullException.ThrowIfNull(challenge);

        var secretHash = SHA256.HashData(Utf8NoBom.GetBytes(password + salt));
        var secretBase64 = Convert.ToBase64String(secretHash);
        var authHash = SHA256.HashData(Utf8NoBom.GetBytes(secretBase64 + challenge));
        return Convert.ToBase64String(authHash);
    }

    public async Task<ObsOperationResult<string>> GetCurrentSceneAsync(
        ObsPrivacySettings settings,
        string? password,
        CancellationToken cancellationToken)
    {
        var result = await ExecuteRequestAsync(
                settings,
                password,
                requestType: "GetCurrentProgramScene",
                requestData: null,
                cancellationToken)
            .ConfigureAwait(false);

        if (!result.IsSuccess)
        {
            return ObsOperationResult<string>.Fail(result.ErrorMessage!, result.Detail);
        }

        if (TryExtractCurrentScene(result.Value, out var sceneName))
        {
            return ObsOperationResult<string>.Ok(sceneName);
        }

        return ObsOperationResult<string>.Fail(
            "OBS returned an unexpected GetCurrentProgramScene response.",
            "Current program scene name was missing from responseData.");
    }

    public async Task<ObsOperationResult<bool>> SetCurrentSceneAsync(
        ObsPrivacySettings settings,
        string? password,
        string sceneName,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(sceneName))
        {
            return ObsOperationResult<bool>.Fail("Target OBS scene name cannot be empty.");
        }

        var result = await ExecuteRequestAsync(
                settings,
                password,
                requestType: "SetCurrentProgramScene",
                requestData: new { sceneName },
                cancellationToken)
            .ConfigureAwait(false);

        return result.IsSuccess
            ? ObsOperationResult<bool>.Ok(true)
            : ObsOperationResult<bool>.Fail(result.ErrorMessage!, result.Detail);
    }

    public async Task<ObsOperationResult<ObsConnectionSnapshot>> TestConnectionAsync(
        ObsPrivacySettings settings,
        string? password,
        CancellationToken cancellationToken)
    {
        var result = await ExecuteRequestAsync(
                settings,
                password,
                requestType: "GetSceneList",
                requestData: null,
                cancellationToken)
            .ConfigureAwait(false);

        if (!result.IsSuccess)
        {
            return ObsOperationResult<ObsConnectionSnapshot>.Fail(result.ErrorMessage!, result.Detail);
        }

        var currentScene = string.Empty;
        var scenes = new List<string>();
        if (result.Value is { ValueKind: JsonValueKind.Object } data)
        {
            TryExtractCurrentScene(data, out currentScene);
            if (data.TryGetProperty("scenes", out var scenesElement) && scenesElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in scenesElement.EnumerateArray())
                {
                    if (entry.ValueKind == JsonValueKind.Object
                        && entry.TryGetProperty("sceneName", out var nameElement)
                        && nameElement.ValueKind == JsonValueKind.String)
                    {
                        var name = nameElement.GetString();
                        if (!string.IsNullOrWhiteSpace(name))
                        {
                            scenes.Add(name);
                        }
                    }
                }
            }
        }

        return ObsOperationResult<ObsConnectionSnapshot>.Ok(
            new ObsConnectionSnapshot(currentScene, Array.AsReadOnly(scenes.ToArray())));
    }

    public async Task<ObsOperationResult<bool>> GetVirtualCamStatusAsync(
        ObsPrivacySettings settings,
        string? password,
        CancellationToken cancellationToken)
    {
        var result = await ExecuteRequestAsync(
                settings,
                password,
                requestType: "GetVirtualCamStatus",
                requestData: null,
                cancellationToken)
            .ConfigureAwait(false);

        if (!result.IsSuccess)
        {
            return ObsOperationResult<bool>.Fail(result.ErrorMessage!, result.Detail);
        }

        if (result.Value is { ValueKind: JsonValueKind.Object } data
            && data.TryGetProperty("outputActive", out var activeProp)
            && (activeProp.ValueKind == JsonValueKind.True || activeProp.ValueKind == JsonValueKind.False))
        {
            return ObsOperationResult<bool>.Ok(activeProp.GetBoolean());
        }

        return ObsOperationResult<bool>.Fail(
            "OBS returned an unexpected GetVirtualCamStatus response.",
            "outputActive was missing from responseData.");
    }

    public async Task<ObsOperationResult<bool>> StopVirtualCamAsync(
        ObsPrivacySettings settings,
        string? password,
        CancellationToken cancellationToken)
    {
        var stopResult = await ExecuteRequestAsync(
                settings,
                password,
                requestType: "StopVirtualCam",
                requestData: null,
                cancellationToken)
            .ConfigureAwait(false);

        var status = await GetVirtualCamStatusAsync(settings, password, cancellationToken).ConfigureAwait(false);
        if (status.IsSuccess)
        {
            return !status.Value
                ? ObsOperationResult<bool>.Ok(false)
                : ObsOperationResult<bool>.Fail(
                    "OBS Virtual Camera remained active after StopVirtualCam.",
                    stopResult.Detail);
        }

        return !stopResult.IsSuccess
            ? ObsOperationResult<bool>.Fail(stopResult.ErrorMessage!, stopResult.Detail)
            : ObsOperationResult<bool>.Fail(status.ErrorMessage!, status.Detail);
    }

    public async Task<ObsOperationResult<bool>> StartVirtualCamAsync(
        ObsPrivacySettings settings,
        string? password,
        CancellationToken cancellationToken)
    {
        var startResult = await ExecuteRequestAsync(
                settings,
                password,
                requestType: "StartVirtualCam",
                requestData: null,
                cancellationToken)
            .ConfigureAwait(false);

        var status = await GetVirtualCamStatusAsync(settings, password, cancellationToken).ConfigureAwait(false);
        if (status.IsSuccess)
        {
            return status.Value
                ? ObsOperationResult<bool>.Ok(true)
                : ObsOperationResult<bool>.Fail(
                    "OBS Virtual Camera remained inactive after StartVirtualCam.",
                    startResult.Detail);
        }

        return !startResult.IsSuccess
            ? ObsOperationResult<bool>.Fail(startResult.ErrorMessage!, startResult.Detail)
            : ObsOperationResult<bool>.Fail(status.ErrorMessage!, status.Detail);
    }

    private static async Task<ObsOperationResult<JsonElement?>> ExecuteRequestAsync(
        ObsPrivacySettings settings,
        string? password,
        string requestType,
        object? requestData,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (!settings.TryValidate(out var validationError))
        {
            return ObsOperationResult<JsonElement?>.Fail(validationError!);
        }

        var uri = settings.BuildWebSocketUri();
        using var socket = new ClientWebSocket();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(settings.EffectiveConnectTimeoutMs));
        var token = timeoutCts.Token;

        try
        {
            await socket.ConnectAsync(uri, token).ConfigureAwait(false);

            var authError = await IdentifyAsync(socket, password, token).ConfigureAwait(false);
            if (authError is not null)
            {
                return authError;
            }

            var requestId = Guid.NewGuid().ToString("N");
            var requestPayload = new Dictionary<string, object?>
            {
                ["op"] = OpRequest,
                ["d"] = BuildRequestBody(requestType, requestId, requestData),
            };
            await SendJsonAsync(socket, requestPayload, token).ConfigureAwait(false);

            return await WaitForRequestResponseAsync(socket, requestId, requestType, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return ObsOperationResult<JsonElement?>.Fail(
                $"OBS WebSocket at {uri} did not respond within {settings.EffectiveConnectTimeoutMs} ms.",
                "Verify OBS Studio is running and Tools -> WebSocket Server Settings is enabled.");
        }
        catch (Exception ex) when (ex is WebSocketException or SocketException or HttpRequestException or TimeoutException)
        {
            return ObsOperationResult<JsonElement?>.Fail(
                $"Could not connect to OBS WebSocket at {uri}.",
                $"{ex.Message} Ensure OBS Studio is running with WebSocket Server enabled.");
        }
    }

    private static Dictionary<string, object?> BuildRequestBody(string requestType, string requestId, object? requestData)
    {
        var body = new Dictionary<string, object?>
        {
            ["requestType"] = requestType,
            ["requestId"] = requestId,
        };
        if (requestData is not null)
        {
            body["requestData"] = requestData;
        }

        return body;
    }

    private static async Task<ObsOperationResult<JsonElement?>?> IdentifyAsync(
        ClientWebSocket socket,
        string? password,
        CancellationToken cancellationToken)
    {
        using var hello = await ReceiveJsonAsync(socket, cancellationToken).ConfigureAwait(false);
        if (hello is null)
        {
            return CloseErrorResult(socket);
        }

        if (!TryGetOpCode(hello.RootElement, out var helloOp) || helloOp != OpHello)
        {
            return ObsOperationResult<JsonElement?>.Fail("Unexpected greeting from OBS WebSocket server.");
        }

        var identifyData = new Dictionary<string, object?>
        {
            ["rpcVersion"] = RpcVersion,
            ["eventSubscriptions"] = 0,
        };

        if (hello.RootElement.TryGetProperty("d", out var helloData)
            && helloData.ValueKind == JsonValueKind.Object
            && helloData.TryGetProperty("authentication", out var authElement)
            && authElement.ValueKind == JsonValueKind.Object)
        {
            if (string.IsNullOrEmpty(password))
            {
                return ObsOperationResult<JsonElement?>.Fail(
                    "OBS WebSocket requires a password.",
                    "Open Appearance -> OBS Scene... and enter your OBS WebSocket password.");
            }

            var salt = authElement.TryGetProperty("salt", out var saltProp) ? saltProp.GetString() : null;
            var challenge = authElement.TryGetProperty("challenge", out var challengeProp) ? challengeProp.GetString() : null;
            if (string.IsNullOrEmpty(salt) || string.IsNullOrEmpty(challenge))
            {
                return ObsOperationResult<JsonElement?>.Fail("OBS WebSocket sent incomplete authentication parameters.");
            }

            identifyData["authentication"] = ComputeAuthentication(password, salt, challenge);
        }

        await SendJsonAsync(
                socket,
                new { op = OpIdentify, d = identifyData },
                cancellationToken)
            .ConfigureAwait(false);

        using var identified = await ReceiveJsonAsync(socket, cancellationToken).ConfigureAwait(false);
        if (identified is null)
        {
            return CloseErrorResult(socket);
        }

        if (!TryGetOpCode(identified.RootElement, out var identifiedOp) || identifiedOp != OpIdentified)
        {
            return ObsOperationResult<JsonElement?>.Fail("OBS WebSocket rejected Identify handshake.");
        }

        return null;
    }

    private static async Task<ObsOperationResult<JsonElement?>> WaitForRequestResponseAsync(
        ClientWebSocket socket,
        string requestId,
        string requestType,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            using var message = await ReceiveJsonAsync(socket, cancellationToken).ConfigureAwait(false);
            if (message is null)
            {
                return CloseErrorResult(socket);
            }

            if (!TryGetOpCode(message.RootElement, out var opCode) || opCode != OpRequestResponse)
            {
                continue;
            }

            if (!message.RootElement.TryGetProperty("d", out var data) || data.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var responseId = data.TryGetProperty("requestId", out var idProp) ? idProp.GetString() : null;
            if (!string.Equals(responseId, requestId, StringComparison.Ordinal))
            {
                continue;
            }

            var succeeded = false;
            var code = 0;
            string? comment = null;
            if (data.TryGetProperty("requestStatus", out var statusProp) && statusProp.ValueKind == JsonValueKind.Object)
            {
                if (statusProp.TryGetProperty("result", out var resultProp) && resultProp.ValueKind == JsonValueKind.True)
                {
                    succeeded = true;
                }

                if (statusProp.TryGetProperty("code", out var codeProp) && codeProp.TryGetInt32(out var parsedCode))
                {
                    code = parsedCode;
                }

                if (statusProp.TryGetProperty("comment", out var commentProp) && commentProp.ValueKind == JsonValueKind.String)
                {
                    comment = commentProp.GetString();
                }
            }

            if (!succeeded)
            {
                var detail = string.IsNullOrWhiteSpace(comment)
                    ? $"OBS WebSocket status code {code}."
                    : $"{comment} (code {code}).";
                return ObsOperationResult<JsonElement?>.Fail(
                    $"OBS rejected '{requestType}'.",
                    detail);
            }

            JsonElement? responseData = null;
            if (data.TryGetProperty("responseData", out var respProp))
            {
                responseData = respProp.Clone();
            }

            return ObsOperationResult<JsonElement?>.Ok(responseData);
        }
    }

    private static ObsOperationResult<JsonElement?> CloseErrorResult(ClientWebSocket socket)
    {
        var closeCode = socket.CloseStatus.HasValue ? (int)socket.CloseStatus.Value : 0;
        if (closeCode == AuthFailedCloseStatus)
        {
            return ObsOperationResult<JsonElement?>.Fail(
                "OBS WebSocket authentication failed.",
                "Verify the password configured in Appearance -> OBS Scene....");
        }

        var description = string.IsNullOrWhiteSpace(socket.CloseStatusDescription)
            ? $"close status {closeCode}"
            : $"{socket.CloseStatusDescription} (close status {closeCode})";
        return ObsOperationResult<JsonElement?>.Fail(
            "OBS WebSocket closed the connection.",
            description);
    }

    private static async Task SendJsonAsync(
        ClientWebSocket socket,
        object payload,
        CancellationToken cancellationToken)
    {
        var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        await socket.SendAsync(
                new ArraySegment<byte>(jsonBytes),
                WebSocketMessageType.Text,
                endOfMessage: true,
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task<JsonDocument?> ReceiveJsonAsync(
        ClientWebSocket socket,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[4096];
        using var stream = new MemoryStream();

        while (true)
        {
            var result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            if (result.Count > 0)
            {
                if (stream.Length + result.Count > MaxInboundMessageBytes)
                {
                    throw new InvalidOperationException("OBS WebSocket message exceeded maximum allowed size.");
                }

                stream.Write(buffer, 0, result.Count);
            }

            if (result.EndOfMessage)
            {
                if (result.MessageType != WebSocketMessageType.Text)
                {
                    throw new InvalidOperationException($"Unexpected WebSocket frame type '{result.MessageType}'.");
                }

                return JsonDocument.Parse(stream.ToArray());
            }
        }
    }

    private static bool TryGetOpCode(JsonElement root, out int opCode)
    {
        opCode = -1;
        return root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("op", out var opProp)
            && opProp.TryGetInt32(out opCode);
    }

    private static bool TryExtractCurrentScene(JsonElement? element, out string sceneName)
    {
        sceneName = string.Empty;
        if (element is not { ValueKind: JsonValueKind.Object } obj)
        {
            return false;
        }

        if (obj.TryGetProperty("currentProgramSceneName", out var prop) && prop.ValueKind == JsonValueKind.String)
        {
            var value = prop.GetString();
            if (!string.IsNullOrWhiteSpace(value))
            {
                sceneName = value;
                return true;
            }
        }

        if (obj.TryGetProperty("sceneName", out var fallbackProp) && fallbackProp.ValueKind == JsonValueKind.String)
        {
            var value = fallbackProp.GetString();
            if (!string.IsNullOrWhiteSpace(value))
            {
                sceneName = value;
                return true;
            }
        }

        return false;
    }
}
