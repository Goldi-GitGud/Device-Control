using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DeviceControl.App.Windows.Actions.Obs;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;
using Xunit;

namespace DeviceControl.Integration.Windows.Obs;

public sealed class ObsPrivacyTests
{
    [Fact]
    public void ComputeAuthentication_MatchesObsWebSocketV5Sha256Vector()
    {
        // Known reference vector:
        // secret = Base64(SHA256("supersecret" + "salt-123"))
        // auth   = Base64(SHA256(secret + "challenge-456"))
        const string password = "supersecret";
        const string salt = "salt-123";
        const string challenge = "challenge-456";

        var secretHash = SHA256.HashData(Encoding.UTF8.GetBytes(password + salt));
        var expected = Convert.ToBase64String(
            SHA256.HashData(Encoding.UTF8.GetBytes(Convert.ToBase64String(secretHash) + challenge)));

        var actual = ObsWebSocketClient.ComputeAuthentication(password, salt, challenge);

        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("127.0.0.1", "ws://127.0.0.1:4455/")]
    [InlineData("localhost", "ws://localhost:4455/")]
    [InlineData("LOCALHOST", "ws://localhost:4455/")]
    [InlineData("::1", "ws://[::1]:4455/")]
    public void Settings_LoopbackHosts_AreAcceptedAndFormatted(string host, string expectedUri)
    {
        var settings = new ObsPrivacySettings
        {
            Host = host,
            Port = 4455,
            PrivacySceneName = "BRB",
        };

        Assert.True(ObsPrivacySettings.IsLoopbackHost(host));
        Assert.True(settings.TryValidate(out var error), error);
        Assert.Equal(expectedUri, settings.BuildWebSocketUri().ToString());
    }

    [Theory]
    [InlineData("192.168.1.50")]
    [InlineData("10.0.0.5")]
    [InlineData("example.com")]
    public void Settings_NonLoopbackHosts_AreRejected(string host)
    {
        var settings = new ObsPrivacySettings
        {
            Host = host,
            Port = 4455,
        };

        Assert.False(ObsPrivacySettings.IsLoopbackHost(host));
        Assert.False(settings.TryValidate(out _));
        Assert.Throws<InvalidOperationException>(() => settings.BuildWebSocketUri());
    }

    [Fact]
    public void Settings_InvalidPort_IsRejected()
    {
        var zeroPort = new ObsPrivacySettings { Port = 0 };
        var highPort = new ObsPrivacySettings { Port = 70000 };

        Assert.False(zeroPort.TryValidate(out _));
        Assert.False(highPort.TryValidate(out _));
    }

    [Fact]
    public void SettingsStore_EncryptsPasswordWithDpapiAndNeverWritesPlaintext()
    {
        var dir = Path.Combine(
            Path.GetTempPath(),
            "devicecontrol-obs-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "obs.json");

        try
        {
            const string secret = "OBS_Test_Secret_987!";
            var settings = new ObsPrivacySettings
            {
                Host = "localhost",
                Port = 4456,
                PrivacySceneName = "Privacy",
            };

            ObsSettingsStore.Save(path, settings, newPlaintextPassword: secret);

            var rawJson = File.ReadAllText(path, Encoding.UTF8);
            Assert.DoesNotContain(secret, rawJson, StringComparison.Ordinal);

            var loaded = ObsSettingsStore.LoadOrDefault(path);
            Assert.True(loaded.Exists);
            Assert.Null(loaded.Warning);
            Assert.Equal("localhost", loaded.Settings.Host);
            Assert.Equal(4456, loaded.Settings.Port);
            Assert.Equal("Privacy", loaded.Settings.PrivacySceneName);
            Assert.True(loaded.Settings.HasPassword);

            Assert.True(ObsSettingsStore.TryUnprotectPassword(
                loaded.Settings.ProtectedPasswordBase64,
                out var decrypted,
                out var decryptError),
                decryptError);
            Assert.Equal(secret, decrypted);

            // Re-saving without specifying a new password preserves the encrypted secret.
            ObsSettingsStore.Save(path, loaded.Settings with { PrivacySceneName = "BRB" });
            var loadedAfterRename = ObsSettingsStore.LoadOrDefault(path);
            Assert.Equal("BRB", loadedAfterRename.Settings.PrivacySceneName);
            Assert.Equal(loaded.Settings.ProtectedPasswordBase64, loadedAfterRename.Settings.ProtectedPasswordBase64);

            // Clearing the password wipes it from disk.
            ObsSettingsStore.Save(path, loadedAfterRename.Settings, clearPassword: true);
            var cleared = ObsSettingsStore.LoadOrDefault(path);
            Assert.False(cleared.Settings.HasPassword);
            Assert.Null(cleared.Settings.ProtectedPasswordBase64);
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    [Fact]
    public async Task WebSocketClient_UnauthenticatedServer_TestsAndSwitchesScenes()
    {
        await using var server = new MockObsWebSocketServer(
            initialScene: "Gaming",
            scenes: ["Gaming", "Desktop", "Privacy"],
            expectedPassword: null);
        server.Start();

        var client = new ObsWebSocketClient();
        var settings = new ObsPrivacySettings
        {
            Host = "127.0.0.1",
            Port = server.Port,
            PrivacySceneName = "Privacy",
        };

        var snapshotResult = await client.TestConnectionAsync(settings, null, CancellationToken.None);
        Assert.True(snapshotResult.IsSuccess, $"{snapshotResult.ErrorMessage} {snapshotResult.Detail}");
        Assert.Equal("Gaming", snapshotResult.Value!.CurrentSceneName);
        Assert.Equal(new[] { "Gaming", "Desktop", "Privacy" }, snapshotResult.Value.SceneNames);

        var setResult = await client.SetCurrentSceneAsync(settings, null, "Privacy", CancellationToken.None);
        Assert.True(setResult.IsSuccess, $"{setResult.ErrorMessage} {setResult.Detail}");

        var getResult = await client.GetCurrentSceneAsync(settings, null, CancellationToken.None);
        Assert.True(getResult.IsSuccess, $"{getResult.ErrorMessage} {getResult.Detail}");
        Assert.Equal("Privacy", getResult.Value);
    }

    [Fact]
    public async Task WebSocketClient_AuthenticatedServer_AcceptsValidPasswordAndRejectsBadPassword()
    {
        await using var server = new MockObsWebSocketServer(
            initialScene: "Main",
            scenes: ["Main", "BRB"],
            expectedPassword: "obs-password-42");
        server.Start();

        var client = new ObsWebSocketClient();
        var settings = new ObsPrivacySettings
        {
            Host = "127.0.0.1",
            Port = server.Port,
            PrivacySceneName = "BRB",
        };

        var wrongResult = await client.GetCurrentSceneAsync(settings, "wrong-password", CancellationToken.None);
        Assert.False(wrongResult.IsSuccess);
        Assert.Contains("authentication", wrongResult.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        var okResult = await client.GetCurrentSceneAsync(settings, "obs-password-42", CancellationToken.None);
        Assert.True(okResult.IsSuccess, $"{okResult.ErrorMessage} {okResult.Detail}");
        Assert.Equal("Main", okResult.Value);
    }

    [Fact]
    public async Task ActionHandler_OffOnAndToggle_RememberAndRestorePreviousSceneOverWebSocket()
    {
        var dir = Path.Combine(
            Path.GetTempPath(),
            "devicecontrol-obs-handler-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "obs.json");

        try
        {
            await using var server = new MockObsWebSocketServer(
                initialScene: "Gaming",
                scenes: ["Gaming", "Privacy"],
                expectedPassword: "handler-secret");
            server.Start();

            ObsSettingsStore.Save(
                path,
                new ObsPrivacySettings
                {
                    Host = "127.0.0.1",
                    Port = server.Port,
                    PrivacySceneName = "Privacy",
                },
                newPlaintextPassword: "handler-secret");

            using var handler = new ObsPrivacyActionHandler(path);

            var off = await handler.ExecuteAsync(Context(ConfigActionCatalog.ObsPrivacyOff), CancellationToken.None);
            Assert.Equal(ActionStatus.Ok, off.Status);
            Assert.Equal("Privacy", server.CurrentScene);

            // Repeated off while already on Privacy stays idempotent and keeps previous scene ("Gaming").
            var offAgain = await handler.ExecuteAsync(Context(ConfigActionCatalog.ObsPrivacyOff), CancellationToken.None);
            Assert.Equal(ActionStatus.Ok, offAgain.Status);
            Assert.Equal("Privacy", server.CurrentScene);

            var on = await handler.ExecuteAsync(Context(ConfigActionCatalog.ObsPrivacyOn), CancellationToken.None);
            Assert.Equal(ActionStatus.Ok, on.Status);
            Assert.Equal("Gaming", server.CurrentScene);

            var toggleOn = await handler.ExecuteAsync(Context(ConfigActionCatalog.ObsPrivacyToggle), CancellationToken.None);
            Assert.Equal(ActionStatus.Ok, toggleOn.Status);
            Assert.Equal("Privacy", server.CurrentScene);

            var toggleOff = await handler.ExecuteAsync(Context(ConfigActionCatalog.ObsPrivacyToggle), CancellationToken.None);
            Assert.Equal(ActionStatus.Ok, toggleOff.Status);
            Assert.Equal("Gaming", server.CurrentScene);
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    [Fact]
    public async Task ActionHandler_BlankSceneOrMissingPreviousScene_FailsCleanly()
    {
        var dir = Path.Combine(
            Path.GetTempPath(),
            "devicecontrol-obs-err-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "obs.json");

        try
        {
            var fakeClient = new FakeObsSceneClient("Privacy");
            using var handler = new ObsPrivacyActionHandler(path, fakeClient);

            // Unconfigured obs.json -> blank PrivacySceneName.
            var blankOff = await handler.ExecuteAsync(Context(ConfigActionCatalog.ObsPrivacyOff), CancellationToken.None);
            Assert.Equal(ActionStatus.Failed, blankOff.Status);
            Assert.Contains("Privacy Scene", blankOff.Message, StringComparison.OrdinalIgnoreCase);

            ObsSettingsStore.Save(
                path,
                new ObsPrivacySettings
                {
                    Host = "127.0.0.1",
                    Port = 4455,
                    PrivacySceneName = "Privacy",
                });

            // OBS is already on "Privacy" without Device Control having switched into it -> cannot restore blindly.
            var restoreWithoutHistory = await handler.ExecuteAsync(Context(ConfigActionCatalog.ObsPrivacyOn), CancellationToken.None);
            Assert.Equal(ActionStatus.Failed, restoreWithoutHistory.Status);
            Assert.Contains("previous", restoreWithoutHistory.Message, StringComparison.OrdinalIgnoreCase);

            // HandlerProvider registers all three built-in OBS actions.
            using var provider = new ObsPrivacyActionHandlerProvider(path, fakeClient);
            var registry = new ActionHandlerRegistry();
            provider.RegisterHandlers(registry, new ConfigDocument());

            Assert.True(registry.TryResolve(ConfigActionCatalog.ObsPrivacyOff, out _));
            Assert.True(registry.TryResolve(ConfigActionCatalog.ObsPrivacyOn, out _));
            Assert.True(registry.TryResolve(ConfigActionCatalog.ObsPrivacyToggle, out _));
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    private static ActionContext Context(string actionId) => new()
    {
        ActionId = actionId,
        DeviceKey = "obs",
        Layer = ActionLayer.UserSession,
        Trigger = "hotkey",
    };

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best-effort cleanup.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup.
        }
    }

    private sealed class FakeObsSceneClient(string currentScene) : IObsSceneClient
    {
        public string CurrentScene { get; private set; } = currentScene;

        public Task<ObsOperationResult<string>> GetCurrentSceneAsync(
            ObsPrivacySettings settings,
            string? password,
            CancellationToken cancellationToken) =>
            Task.FromResult(ObsOperationResult<string>.Ok(CurrentScene));

        public Task<ObsOperationResult<bool>> SetCurrentSceneAsync(
            ObsPrivacySettings settings,
            string? password,
            string sceneName,
            CancellationToken cancellationToken)
        {
            CurrentScene = sceneName;
            return Task.FromResult(ObsOperationResult<bool>.Ok(true));
        }

        public Task<ObsOperationResult<ObsConnectionSnapshot>> TestConnectionAsync(
            ObsPrivacySettings settings,
            string? password,
            CancellationToken cancellationToken) =>
            Task.FromResult(ObsOperationResult<ObsConnectionSnapshot>.Ok(
                new ObsConnectionSnapshot(CurrentScene, new[] { CurrentScene })));

        public bool VirtualCamActive { get; set; }

        public Task<ObsOperationResult<bool>> GetVirtualCamStatusAsync(
            ObsPrivacySettings settings,
            string? password,
            CancellationToken cancellationToken) =>
            Task.FromResult(ObsOperationResult<bool>.Ok(VirtualCamActive));

        public Task<ObsOperationResult<bool>> StopVirtualCamAsync(
            ObsPrivacySettings settings,
            string? password,
            CancellationToken cancellationToken)
        {
            VirtualCamActive = false;
            return Task.FromResult(ObsOperationResult<bool>.Ok(false));
        }

        public Task<ObsOperationResult<bool>> StartVirtualCamAsync(
            ObsPrivacySettings settings,
            string? password,
            CancellationToken cancellationToken)
        {
            VirtualCamActive = true;
            return Task.FromResult(ObsOperationResult<bool>.Ok(true));
        }
    }

    private sealed class MockObsWebSocketServer : IAsyncDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly string[] scenes;
        private readonly string? expectedPassword;
        private readonly CancellationTokenSource cts = new();
        private Task? acceptLoop;

        public MockObsWebSocketServer(string initialScene, string[] scenes, string? expectedPassword)
        {
            CurrentScene = initialScene;
            this.scenes = scenes;
            this.expectedPassword = expectedPassword;
        }

        public int Port { get; private set; }

        public string CurrentScene { get; private set; }

        public void Start()
        {
            listener.Start();
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            acceptLoop = Task.Run(() => AcceptLoopAsync(cts.Token));
        }

        public async ValueTask DisposeAsync()
        {
            cts.Cancel();
            listener.Stop();
            if (acceptLoop is not null)
            {
                try
                {
                    await acceptLoop.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Expected on shutdown.
                }
            }

            cts.Dispose();
        }

        private async Task AcceptLoopAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (SocketException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }

                _ = Task.Run(() => HandleClientAsync(client, cancellationToken), cancellationToken);
            }
        }

        private async Task HandleClientAsync(TcpClient tcpClient, CancellationToken cancellationToken)
        {
            using var _ = tcpClient;
            using var stream = tcpClient.GetStream();

            var key = await ReadUpgradeKeyAsync(stream, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrEmpty(key))
            {
                return;
            }

            var acceptBytes = SHA1.HashData(
                Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11"));
            var response =
                "HTTP/1.1 101 Switching Protocols\r\n"
                + "Upgrade: websocket\r\n"
                + "Connection: Upgrade\r\n"
                + $"Sec-WebSocket-Accept: {Convert.ToBase64String(acceptBytes)}\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(response), cancellationToken).ConfigureAwait(false);

            using var socket = WebSocket.CreateFromStream(
                stream,
                isServer: true,
                subProtocol: null,
                keepAliveInterval: TimeSpan.FromMinutes(1));

            const string salt = "mock-salt";
            const string challenge = "mock-challenge";

            object helloData = expectedPassword is null
                ? new { obsWebSocketVersion = "5.4.0", rpcVersion = 1 }
                : new
                {
                    obsWebSocketVersion = "5.4.0",
                    rpcVersion = 1,
                    authentication = new { challenge, salt },
                };

            await SendJsonAsync(socket, new { op = 0, d = helloData }, cancellationToken).ConfigureAwait(false);

            using var identify = await ReceiveJsonAsync(socket, cancellationToken).ConfigureAwait(false);
            if (identify is null)
            {
                return;
            }

            if (expectedPassword is not null)
            {
                var suppliedAuth = identify.RootElement.TryGetProperty("d", out var idData)
                    && idData.TryGetProperty("authentication", out var authProp)
                        ? authProp.GetString()
                        : null;
                var expectedAuth = ObsWebSocketClient.ComputeAuthentication(expectedPassword, salt, challenge);
                if (!string.Equals(suppliedAuth, expectedAuth, StringComparison.Ordinal))
                {
                    await socket.CloseOutputAsync(
                            (WebSocketCloseStatus)4009,
                            "Authentication failed.",
                            cancellationToken)
                        .ConfigureAwait(false);
                    return;
                }
            }

            await SendJsonAsync(socket, new { op = 2, d = new { negotiatedRpcVersion = 1 } }, cancellationToken)
                .ConfigureAwait(false);

            while (!cancellationToken.IsCancellationRequested && socket.State == WebSocketState.Open)
            {
                using var reqDoc = await ReceiveJsonAsync(socket, cancellationToken).ConfigureAwait(false);
                if (reqDoc is null)
                {
                    break;
                }

                if (!reqDoc.RootElement.TryGetProperty("d", out var dProp))
                {
                    continue;
                }

                var requestType = dProp.GetProperty("requestType").GetString() ?? string.Empty;
                var requestId = dProp.GetProperty("requestId").GetString() ?? string.Empty;

                object responsePayload;
                switch (requestType)
                {
                    case "GetCurrentProgramScene":
                        responsePayload = new
                        {
                            op = 7,
                            d = new
                            {
                                requestType,
                                requestId,
                                requestStatus = new { result = true, code = 100 },
                                responseData = new { currentProgramSceneName = CurrentScene },
                            },
                        };
                        break;

                    case "SetCurrentProgramScene":
                        var nextScene = dProp.GetProperty("requestData").GetProperty("sceneName").GetString() ?? string.Empty;
                        if (!scenes.Contains(nextScene, StringComparer.Ordinal))
                        {
                            responsePayload = new
                            {
                                op = 7,
                                d = new
                                {
                                    requestType,
                                    requestId,
                                    requestStatus = new { result = false, code = 600, comment = $"Scene '{nextScene}' not found." },
                                },
                            };
                        }
                        else
                        {
                            CurrentScene = nextScene;
                            responsePayload = new
                            {
                                op = 7,
                                d = new
                                {
                                    requestType,
                                    requestId,
                                    requestStatus = new { result = true, code = 100 },
                                    responseData = new { },
                                },
                            };
                        }

                        break;

                    case "GetSceneList":
                        responsePayload = new
                        {
                            op = 7,
                            d = new
                            {
                                requestType,
                                requestId,
                                requestStatus = new { result = true, code = 100 },
                                responseData = new
                                {
                                    currentProgramSceneName = CurrentScene,
                                    scenes = scenes.Select(name => new { sceneName = name }).ToArray(),
                                },
                            },
                        };
                        break;

                    default:
                        responsePayload = new
                        {
                            op = 7,
                            d = new
                            {
                                requestType,
                                requestId,
                                requestStatus = new { result = false, code = 204, comment = $"Unknown requestType '{requestType}'." },
                            },
                        };
                        break;
                }

                await SendJsonAsync(socket, responsePayload, cancellationToken).ConfigureAwait(false);
            }
        }

        private static async Task<string?> ReadUpgradeKeyAsync(NetworkStream stream, CancellationToken cancellationToken)
        {
            var sb = new StringBuilder();
            var buf = new byte[1024];
            while (sb.Length < 8192)
            {
                var read = await stream.ReadAsync(buf, cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    return null;
                }

                sb.Append(Encoding.ASCII.GetString(buf, 0, read));
                if (sb.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
                {
                    break;
                }
            }

            foreach (var line in sb.ToString().Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.StartsWith("Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase))
                {
                    return line["Sec-WebSocket-Key:".Length..].Trim();
                }
            }

            return null;
        }

        private static async Task SendJsonAsync(WebSocket socket, object payload, CancellationToken cancellationToken)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
            await socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, cancellationToken)
                .ConfigureAwait(false);
        }

        private static async Task<JsonDocument?> ReceiveJsonAsync(WebSocket socket, CancellationToken cancellationToken)
        {
            var buffer = new byte[4096];
            using var ms = new MemoryStream();
            while (true)
            {
                var result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken)
                    .ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    return null;
                }

                if (result.Count > 0)
                {
                    ms.Write(buffer, 0, result.Count);
                }

                if (result.EndOfMessage)
                {
                    return JsonDocument.Parse(ms.ToArray());
                }
            }
        }
    }
}
