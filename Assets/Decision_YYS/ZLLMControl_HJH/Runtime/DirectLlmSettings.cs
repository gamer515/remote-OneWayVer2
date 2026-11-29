using System;
using System.Collections.Generic;
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
#endif
using UnityEngine;

namespace OneWay.Decision.DirectLlm
{
    public enum DirectLlmProvider { Gemini, Groq, Cloudflare }

    [Serializable]
    public sealed class DirectLlmEndpoint
    {
        public DirectLlmProvider provider;
        public bool enabled = true;
        public string model;
        public DirectLlmEndpoint(DirectLlmProvider provider, string model)
        { this.provider = provider; this.model = model; }
    }

    [Serializable]
    public sealed class DirectLlmOptions
    {
        [Range(3, 120)] public int timeoutSeconds = 30;
        [Tooltip("요청(이야기 구간)마다 첫 공급자를 순환합니다. 실패하면 다음 공급자를 한 번씩 시도합니다.")]
        public bool roundRobin = true;
        public List<DirectLlmEndpoint> endpoints = new List<DirectLlmEndpoint>
        {
            new DirectLlmEndpoint(DirectLlmProvider.Gemini, "gemini-2.5-flash"),
            new DirectLlmEndpoint(DirectLlmProvider.Groq, "openai/gpt-oss-20b"),
            new DirectLlmEndpoint(DirectLlmProvider.Cloudflare, "@cf/meta/llama-3.1-8b-instruct-fast")
        };
    }

    /// <summary>Credentials are deliberately not serialized into Unity assets.</summary>
    [CreateAssetMenu(menuName = "Decision/Direct LLM Settings", fileName = "DirectLlmSettings")]
    public sealed class DirectLlmSettings : ScriptableObject
    {
        public DirectLlmOptions options = new DirectLlmOptions();
        public DirectLlmClient CreateClient() => new DirectLlmClient(options);

        public static DirectLlmClient CreateProjectClient(bool gameplay = false)
        {
            var options = Resources.Load<DirectLlmSettings>(nameof(DirectLlmSettings))?.options ?? new DirectLlmOptions();
            return gameplay
                ? new DirectLlmClient(options, requestTimeoutSeconds: Math.Min(options.timeoutSeconds, 12),
                    providerCooldown: TimeSpan.FromMinutes(2))
                : new DirectLlmClient(options);
        }
    }

    public sealed class DirectLlmCredentials
    {
        public string ApiKey { get; }
        public string AccountId { get; }
        public DirectLlmCredentials(string apiKey, string accountId = null)
        { ApiKey = apiKey?.Trim(); AccountId = accountId?.Trim(); }

        public static DirectLlmCredentials FromEnvironment(DirectLlmProvider provider)
        {
            string name = provider == DirectLlmProvider.Gemini ? "GEMINI_API_KEY" :
                provider == DirectLlmProvider.Groq ? "GROQ_API_KEY" : "CLOUDFLARE_API_TOKEN";
            return new DirectLlmCredentials(Read(name), provider == DirectLlmProvider.Cloudflare ? Read("CLOUDFLARE_ACCOUNT_ID") : null);
        }

        private static string Read(string name)
        {
#if UNITY_EDITOR
            string inspectorValue = ReadInspectorValue(name);
            if (!string.IsNullOrWhiteSpace(inspectorValue)) return inspectorValue;
#endif
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            string packagedValue = (string)WindowsCredentialFile.Values.Value?[name];
            if (!string.IsNullOrWhiteSpace(packagedValue)) return packagedValue;
#endif
            string value = Environment.GetEnvironmentVariable(name);
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
            if (string.IsNullOrWhiteSpace(value)) value = Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User);
#endif
            return value;
        }

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static async void CheckWindowsApiConnection()
        {
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-onewayApiCheck") < 0) return;
            int exitCode = 2;
            try
            {
                if (WindowsCredentialFile.Values.Value == null)
                {
                    Debug.LogWarning("[OneWayApiCheck] Windows API 설정을 읽을 수 없습니다.");
                    return;
                }
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                const string test = "[{\"role\":\"user\",\"content\":\"Respond only with JSON {\\\"text\\\":\\\"OK\\\"}.\"}]";
                var result = await DirectLlmSettings.CreateProjectClient(gameplay: true).GenerateDialogueAsync(test,
                    deadline.Token, text => text == "OK" ? null : "UnexpectedProbeReply");
                Debug.Log($"[OneWayApiCheck] Success: {result.Provider} / {result.Model}");
                exitCode = 0;
            }
            catch (DirectLlmGenerationException error)
            {
                Debug.LogWarning("[OneWayApiCheck] " + error.Message);
            }
            catch (Exception error)
            {
                Debug.LogWarning("[OneWayApiCheck] " + error.GetType().Name);
            }
            finally
            {
                Application.Quit(exitCode);
            }
        }

        private static class WindowsCredentialFile
        {
            internal static readonly Lazy<JObject> Values = new Lazy<JObject>(ReadFile);

            [StructLayout(LayoutKind.Sequential)]
            private struct DataBlob
            {
                internal int Size;
                internal IntPtr Data;
            }

            [DllImport("crypt32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            private static extern bool CryptUnprotectData(ref DataBlob input, IntPtr description, IntPtr entropy,
                IntPtr reserved, IntPtr prompt, uint flags, out DataBlob output);

            [DllImport("kernel32.dll")]
            private static extern IntPtr LocalFree(IntPtr memory);

            private static JObject ReadFile()
            {
                string path = Path.Combine(Path.GetDirectoryName(Application.dataPath), "OneWay.api.dat");
                if (!File.Exists(path)) return null;
                try
                {
                    byte[] encrypted = File.ReadAllBytes(path);
                    if (encrypted.Length == 0 || encrypted.Length > 64 * 1024) return null;
                    var pinned = GCHandle.Alloc(encrypted, GCHandleType.Pinned);
                    DataBlob output = default;
                    try
                    {
                        var input = new DataBlob { Size = encrypted.Length, Data = pinned.AddrOfPinnedObject() };
                        const uint forbidUi = 1;
                        if (!CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, forbidUi, out output))
                        {
                            Debug.LogWarning("[LocalStory] 현재 Windows 계정으로 OneWay.api.dat을 열 수 없습니다.");
                            return null;
                        }
                        var plaintext = new byte[output.Size];
                        try
                        {
                            Marshal.Copy(output.Data, plaintext, 0, plaintext.Length);
                            var settings = JObject.Parse(Encoding.UTF8.GetString(plaintext));
                            Debug.Log("[LocalStory] Windows 계정의 API 설정을 불러왔습니다.");
                            return settings;
                        }
                        finally
                        {
                            Array.Clear(plaintext, 0, plaintext.Length);
                            Marshal.Copy(plaintext, 0, output.Data, plaintext.Length);
                        }
                    }
                    finally
                    {
                        if (output.Data != IntPtr.Zero) LocalFree(output.Data);
                        pinned.Free();
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
                {
                    Debug.LogWarning("[LocalStory] OneWay.api.dat을 읽을 수 없습니다.");
                    return null;
                }
            }
        }
#endif

#if UNITY_EDITOR
        private static string InspectorKey(string name) => "OneWay.DirectLlm." + Application.dataPath + "." + name;

        public static string ReadInspectorValue(string name) => UnityEditor.EditorPrefs.GetString(InspectorKey(name), "");

        public static void SaveInspectorValue(string name, string value)
        {
            if (string.IsNullOrWhiteSpace(value)) UnityEditor.EditorPrefs.DeleteKey(InspectorKey(name));
            else UnityEditor.EditorPrefs.SetString(InspectorKey(name), value.Trim());
        }
#endif
    }
}
