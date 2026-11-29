using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace OneWay.Decision.DirectLlm
{
    /// <summary>Adapts the direct HTTP client to the dialogue queue and the full-story comparison tool.</summary>
    public sealed class DirectStoryGenerator
    {
        public const string ModelName = "Direct HTTP";
        internal const string DialogueOrigin = "DirectEmotion";
        private readonly DirectLlmClient client;
        private int busy;
        public DirectStoryGenerator(DirectLlmClient client) => this.client = client ?? throw new ArgumentNullException(nameof(client));

        public Task<DirectLlmResult> RewriteDialogueAsync(LocalStoryEmotionLine line, string emotion, string original,
            CancellationToken token) => client.GenerateDialogueAsync(DialogueMessages(line, emotion, original, nextRun: true),
                token, text => LocalStoryDialogueRules.Rejection(original, text));

        internal const string FreeRewriteSystemPrompt =
            "같은 장소의 대사를 함께 읽고, 각 줄을 실제 사람이 말하는 것처럼 자연스러운 한국어로 다시 써 줘. " +
            "원문의 뜻과 장면에서 그 말을 하는 이유는 유지해 줘. 어순과 문장 구조, 표현은 자유롭게 바꿔도 돼. " +
            "원문에 없는 사실이나 의도는 추가하지 말고, 자연스럽게 바꾸기 어려운 줄은 원문을 그대로 써 줘.\n\n" +
            "입력 대사 ID별 최종 문장을 JSON으로 반환해 줘.\n{\"lines\":[{\"id\":\"입력 대사 ID\",\"text\":\"최종 대사\"}]}";

        internal Task<DirectLlmResult> RewriteDialogueBatchAsync(JObject input, CancellationToken token, bool freeRewrite,
            Func<string, string> rejectBatch) =>
            client.GenerateDialogueBatchAsync(new JArray(
                new JObject
                {
                    ["role"] = "system",
                    ["content"] = freeRewrite ? FreeRewriteSystemPrompt :
                        "한 장소의 대본을 읽어 줘. 수정 대상은 sections[].lines에 있고, 각 줄은 [ID, NPC ID, 지정 감정, 원문]이야.\n\n" +
                        LocalStoryDialogueRules.NextRunInstructions + "\n\n" +
                        "각 입력 ID를 한 번씩 포함한 JSON만 반환해 줘.\n{\"lines\":[{\"id\":\"1\",\"text\":\"최종 대사\"}]}"
                },
                new JObject { ["role"] = "user", ["content"] = input.ToString(Formatting.None) }
            ).ToString(Formatting.None), token, rejectBatch);

        internal static string DialogueMessages(LocalStoryEmotionLine line, string emotion, string original, bool nextRun = false)
        {
            var input = new JObject
            {
                ["npc"] = new JObject
                {
                    ["name"] = line.name, ["role"] = line.role, ["personality"] = line.personality,
                    ["speechStyle"] = line.speechStyle, ["publicFacts"] = new JArray(line.publicFacts ?? Array.Empty<string>())
                },
                ["emotion"] = emotion,
                ["original"] = original
            };
            return new JArray(new JObject
            {
                ["role"] = "user",
                ["content"] = "NPC의 특징과 감정을 반영해 원문 대사를 바꿔 줘. 응답 형식은 JSON {\"text\":\"변경된 대사\"}로 해 줘.\n" +
                    (nextRun ? LocalStoryDialogueRules.NextRunInstructions + "\n" +
                        LocalStoryDialogueLength.PromptRule(original) : "") + "\n" +
                    input.ToString(Formatting.None)
            }).ToString(Formatting.None);
        }

        public async Task GenerateRuntimeAsync(LocalStoryTestReport report, CancellationToken token)
        {
            if (report?.original?.MainStory == null) throw new ArgumentException("A populated LocalStoryTestReport is required.");
            token.ThrowIfCancellationRequested();
            if (Interlocked.CompareExchange(ref busy, 1, 0) != 0) throw new InvalidOperationException("This generator is already processing a story.");
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
            LocalStoryLifetime.Register(lifetime);
            try
            {
                report.model = ModelName;
                report.generationIdentity = client.Identity;
                report.runtimePath = "HTTPS / provider APIs";
                await LocalStorySections.Generate(report, lifetime.Token, async (input, correction, ct, progress) =>
                {
                    var source = LocalStorySections.Slice(report.original, input.start, input.count);
                    var result = await client.GenerateAsync(correction ? input.correctionPrompt : input.prompt,
                        input.maxTokens, input.seed, ct,
                        json => LocalStoryRewrite.TryBuild(json, source, report.interactionMemory, out _, out _));
                    // The section pipeline still performs paragraph/situation/example-copy validation.
                    return ToModelOutput(result);
                });
                report.generationWinner = ModelName;
            }
            finally
            {
                LocalStoryLifetime.Unregister(lifetime);
                Volatile.Write(ref busy, 0);
            }
        }

        public static LocalStoryModelOutput ToModelOutput(DirectLlmResult result)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            return new LocalStoryModelOutput
            {
                json = result.CardsJson, backend = "Direct / " + result.Provider + " / " + result.Model,
                generationSeconds = result.TotalSeconds, firstTextSeconds = -1,
                inputTokens = result.InputTokens, outputTokens = result.OutputTokens, tokenLimitReached = false,
                fallback = string.Join(" / ", result.Attempts.Where(a => a.Code != "Success").Select(a => a.Provider + ":" + a.Code))
            };
        }
    }
}
