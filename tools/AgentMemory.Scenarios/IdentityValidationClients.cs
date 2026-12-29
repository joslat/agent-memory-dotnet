using System.ClientModel;
using System.ClientModel.Primitives;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentMemory.Inference;
using Microsoft.Extensions.AI;
using OpenAI;

namespace AgentMemory.Scenarios;

/// <summary>A small, fixed-provider acceptance campaign. Every actual inference HTTP attempt is metered.</summary>
internal sealed class IdentityValidationClients : IDisposable
{
    /// <summary>
    /// Cumulative campaign guards, shared by the full and four-case profiles. History: USD 1 with 200/800 (full) and 60/180
    /// (four cases) until 2026-11-13; full chat 260 that night; then, on the owner's approval of the budget ("all budget
    /// approved ... be conservative"), USD 2 and one shared 500 chat / 1,600 embedding guard; then, for the standing
    /// benchmark reruns of person continuity (owner: "all approved"), USD 3 with 800 chat / 2,400 embedding; USD 4 for
    /// the busy variant; USD 5.5 (2,000 / 6,000) after the old-model busy run hit USD 4 mid-run, for its rerun and the
    /// ablations; USD 6.5 (2,200 / 7,800; the attempt guard must bind before the dollar cap) for the repeat of the busy head-to-head; USD 10.5
    /// (2,700 / 7,800) for the independent identity gold (ILC-23, owner "go for it"; about USD 4 planned); USD 12 (3,100 /
    /// 7,800) for the people-recall head-to-head (ILC-33, owner "all of it": two old and two new busy runs, about USD 2.4
    /// measured from earlier busy runs at 0.50 old and 0.69 new); USD 15 (3,800 / 7,800) on 25 Nov 2026 for the sealed
    /// whos-who-v4 measurement of the first-name namesake fix (owner: "run both", and a standing approval of paid checks
    /// up to USD 4 that make sense): a run books about USD 0.82 here and costs about USD 0.11 at list price; USD 32 (5,400 /
    /// 10,000) the same day for six whos-who-v1 runs measuring IDENTITY-SHARED-NAME-FACTS against the eighth check's six
    /// (about USD 2 at list price, under the same standing approval; a run books about seven times what it costs). The
    /// ledger is never reset.
    /// </summary>
    internal const int FullScenarioChatAttempts=5400; // stays below the dollar cap even at full-size requests
    /// <summary>
    /// v20s (24 Dec 2026): a sealed read whose questions needed about 7,200 chat attempts stopped at the fixed cap after 137
    /// of 200 questions. AM_SCENARIO_CHAT_ATTEMPTS raises (or lowers) the cap for one run, 1 to 20,000; unset or empty it is
    /// <see cref="FullScenarioChatAttempts"/>, and anything else is refused, never ignored. The dollar cap still holds.
    /// </summary>
    internal static int ChatAttemptLimit(string? value)
    {
        if(string.IsNullOrWhiteSpace(value)) return FullScenarioChatAttempts;
        if(int.TryParse(value.Trim(),System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out var limit) && limit is >= 1 and <= 20000)
            return limit;
        throw new ArgumentException($"AM_SCENARIO_CHAT_ATTEMPTS must be a whole number from 1 to 20000, not '{value}'.");
    }
    internal static int ChatAttemptLimit() => ChatAttemptLimit(Environment.GetEnvironmentVariable("AM_SCENARIO_CHAT_ATTEMPTS"));
    internal const int CampaignEmbeddingAttempts=10000;
    internal const decimal CampaignMaximumUsd=32m;
    // 3 Dec 2026: with no retries the tool moved on after each refusal at about 30 calls a second, and a provider block
    // (HTTP 429, then 403 from its firewall) refused 975 and 2130 calls in two runs before a guard script killed them.
    // Past this many refusals in a row nothing more is sent: a run with refused calls is not measured anyway.
    internal const int ProviderRefusalStop=5;

    internal const string Endpoint = "https://api-inference.bitdeer.ai/v1";
    /// <summary>
    /// The planned chat model: GLM-5.3-Flash unless BITDEER_MODEL names another (21 Dec 2026: GLM refused or timed out
    /// for nine hours, so a measurement series may run on another Bitdeer model; the provider settings must name the same).
    /// </summary>
    internal static readonly string ChatModel = Environment.GetEnvironmentVariable("BITDEER_MODEL") is { Length: > 0 } model ? model : "zai-org/GLM-5.3-Flash";
    /// <summary>The reasoning effort a request that names none is sent with: "low" unless AM_SCENARIO_REASONING names another.</summary>
    internal static readonly string DefaultReasoning = Environment.GetEnvironmentVariable("AM_SCENARIO_REASONING") is { Length: > 0 } effort ? effort : "low";
    internal const string EmbeddingModel = "BAAI/bge-m3";
    private readonly CampaignBudget _budget;
    private readonly List<HttpClient> _http = [];
    public IChatClient Writer { get; }
    public IChatClient Answer { get; }
    public IChatClient Adjudicator { get; }
    private readonly Func<string,string,OpenAIClient> _clientFor;
    public IEmbeddingGenerator<string,Embedding<float>> Embeddings { get; }

    public bool Exhausted => _budget.Exhausted;
    /// <summary>Why the clients stopped sending when the provider refused calls; null otherwise (the budget's own cap included).</summary>
    public string? ProviderStop => _budget.ProviderStop;
    public object Summary => _budget.Summary;

    public static object Plan => PlanFor(false);
    public static object FullScenarioPlan => PlanFor(true);
    internal static object PlanFor(bool fullScenario, string? profile = null) => new
    {
        kind="budget_execution_plan",profile=profile ?? (fullScenario?"bariloche-49":"identity-four-cases"), endpoint=Endpoint,chatModel=ChatModel,embeddingModel=EmbeddingModel,
        roles=new[] { "selected-writer-or-extractor-with-chat-update-fallback","identity-adjudication","answer","embedding" },
        extractionPath="Selected bounded arm, recorded as effectiveIngestion in the execution plan", maxCandidates=4, maxAdjudicationsPerIngestion=2, adjudicatorOutputTokens=1024, contextualConfirmationTypes=new[] { "EVENT", "PERSON", "ORGANIZATION" },
        maximumCampaignUsd=CampaignMaximumUsd,maximumChatHttpAttempts=ChatAttemptLimit(),maximumEmbeddingHttpAttempts=CampaignEmbeddingAttempts,
        maximumRequestBytes=131072,maximumOutputTokens=4096,reasoningEffort=DefaultReasoning,httpTimeoutSeconds=45,sdkRetries=0,
        accounting="Persistently reserve worst-case cost before dispatch; no refunds on unknown outcomes",
        inputTokenBound="UTF8 request bytes plus 4096 framing tokens; text-only requests",
        listPricesUsdPerMillion=new { chatInput=0.15m,chatOutput=0.50m,embeddingInput=0.01m },
        priceChecked="2026-11-11",
        sources=new[] { "https://www.bitdeer.ai/en/services/ai-inference/mdl-da9jcesfhomc73a6j740",
            "https://www.bitdeer.ai/en/services/ai-inference/mdl-da4tifpllsks739jr5gg" }
    };

    public IdentityValidationClients(InferenceProviderSettings settings,string campaignPath,string callsPath,Func<string,HttpMessageHandler>? transportFactory=null,bool writerMode=false,bool fullScenario=false,ProviderPace? pace=null,RecordedReplies? replay=null,TimeSpan? requestTimeout=null)
    {
        if(settings.Provider!=InferenceProvider.Bitdeer || settings.Endpoint.TrimEnd('/')!=Endpoint ||
            settings.Model!=ChatModel || settings.EffectiveExtractionModel!=ChatModel || settings.EmbeddingModel!=EmbeddingModel ||
            settings.EmbeddingEndpoint is not null && settings.EmbeddingEndpoint.TrimEnd('/')!=Endpoint ||
            settings.EmbeddingProvider is not (InferenceProvider.None or InferenceProvider.Bitdeer))
            throw new InvalidOperationException("Bounded identity validation requires the explicitly planned Bitdeer models and endpoint.");
        if(fullScenario && !writerMode) throw new ArgumentException("The full Bariloche profile requires the store-aware writer.");
        _budget=new CampaignBudget(campaignPath,callsPath,fullScenario);
        OpenAIClient Client(string role,string? model=null)
        {
            var credential=role=="embedding"?settings.EmbeddingApiKey??settings.ApiKey:settings.ApiKey;
            // R9-REPLAY: a dry replay has no route to the provider at all, so even a defect cannot send a request.
            var transport=replay is { Misses:ReplayMisses.Fail } ? new NoRouteHandler()
                : transportFactory?.Invoke(role) ?? new SocketsHttpHandler { AllowAutoRedirect=false };
            // The request is timed inside the budget handler, after the pace admitted it: a wait for the pace (an hour cap, a
            // refusal's pause) must not count against the request's own timeout (v17s read G, 22 Dec 2026).
            var http=new HttpClient(new BudgetHandler(_budget,role,credential,pace,replay,requestTimeout??TimeSpan.FromSeconds(45),model??ChatModel,model is null)
            { InnerHandler=transport }) { Timeout=Timeout.InfiniteTimeSpan };
            _http.Add(http);
            return new(new ApiKeyCredential(credential),new OpenAIClientOptions
            { Endpoint=new Uri(Endpoint),NetworkTimeout=Timeout.InfiniteTimeSpan,RetryPolicy=new ClientRetryPolicy(0),
                Transport=new HttpClientPipelineTransport(http) });
        }
        _clientFor=(role,model)=>Client(role,model);
        Writer=Client(writerMode?"store-aware-writer-and-update-fallback":"unified-extraction").GetChatClient(ChatModel).AsIChatClient();
        Answer=Client("answer").GetChatClient(ChatModel).AsIChatClient();
        Adjudicator=Client("identity-adjudication").GetChatClient(ChatModel).AsIChatClient();
        Embeddings=Client("embedding").GetEmbeddingClient(EmbeddingModel).AsIEmbeddingGenerator();
    }

    /// <summary>
    /// HELD-RECORD-PASS (<c>--held-pass-model</c>): a chat client for the pass's reader on another planned model, built as the others
    /// are (the same provider, pace, budget and recording and replay) under its own role "held-record-pass", so its calls are
    /// recorded in inference-http.jsonl and replayable. It sends the reasoning effort the request names and none otherwise (the
    /// other roles default to <see cref="DefaultReasoning"/>). The caller disposes it with these clients' own (it is tracked here).
    /// </summary>
    public IChatClient HeldPass(string model)
    {
        if(string.IsNullOrWhiteSpace(model)) throw new ArgumentException("The held-record pass model needs a name.",nameof(model));
        var client=_clientFor("held-record-pass",model).GetChatClient(model).AsIChatClient();
        _extra.Add(client);
        return client;
    }
    private readonly List<IChatClient> _extra=[];

    public void Dispose()
    {
        foreach(var extra in _extra) extra.Dispose();
        Writer.Dispose(); Answer.Dispose(); Adjudicator.Dispose(); Embeddings.Dispose();
        foreach(var http in _http) http.Dispose();
        _budget.Dispose();
    }

    /// <summary>R9-REPLAY: the inner transport of a dry replay; nothing is ever sent.</summary>
    private sealed class NoRouteHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken) =>
            throw new InvalidOperationException("A dry replay sends nothing to the provider.");
    }

    private sealed class BudgetHandler(CampaignBudget budget,string role,string apiKey,ProviderPace? pace,RecordedReplies? replay,TimeSpan requestTimeout,string plannedModel,bool defaultReasoning) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)
        {
            var bytes=request.Content is null?[]:await request.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            // 128 KiB: the evidence editor sends up to 48,000 characters of sessions and 120 lines (EDITOR-LIB2: five of its
            // 146 requests passed the old 32 KiB and were refused, so the editor was skipped on them). Still a guard on a
            // runaway request; the money guard caps what is spent.
            if(bytes.Length is 0 or >131072 || request.Method!=HttpMethod.Post ||
                request.RequestUri is not { Scheme:"https",Host:"api-inference.bitdeer.ai",IsDefaultPort:true } uri ||
                !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.UserInfo) ||
                uri.AbsolutePath is not ("/v1/chat/completions" or "/v1/embeddings"))
                throw new InvalidOperationException("An unplanned inference route or oversize request was refused before dispatch.");
            var embedding=uri.AbsolutePath=="/v1/embeddings";
            var routed=false;
            string? routedModel=null;
            if(!embedding)
            {
                var planned=JsonNode.Parse(bytes)!.AsObject();
                if(!planned.ContainsKey("max_completion_tokens") && !planned.ContainsKey("max_tokens"))
                {
                    planned["max_tokens"]=4096;
                }
                // This fixed reasoning model otherwise defaults to maximum thinking, which can
                // consume the whole cap without producing JSON. Keep the cap, limit the effort.
                // PAST-REASON (iteration 388): a request that names its own effort keeps it; every other request is as before.
                if(defaultReasoning && !planned.ContainsKey("reasoning_effort")) planned["reasoning_effort"]=DefaultReasoning;
                // MODEL-BENCH end-to-end step: the line judge's requests alone may go to another model (JudgeRoute); and
                // EDITOR-FRESH-LIB: the evidence editor's alone, to its own.
                routedModel=JudgeRoute.Route(planned,JudgeRoute.Model,JudgeRoute.Reasoning,JudgeRoute.EditorModel,JudgeRoute.EditorReasoning);
                routed=routedModel is not null;
                bytes=JsonSerializer.SerializeToUtf8Bytes(planned);
                // The same 128 KiB as the route guard above, after the caps are added (EDITOR-LIB3 hit this one next).
                if(bytes.Length>131072) throw new InvalidOperationException("The capped request exceeds its input budget.");
                request.Content=new ByteArrayContent(bytes);
                request.Content.Headers.ContentType=new("application/json");
            }
            using var document=JsonDocument.Parse(bytes);
            var root=document.RootElement;
            if(root.GetProperty("model").GetString()!=(embedding?EmbeddingModel:routedModel??plannedModel))
                throw new InvalidOperationException("An unplanned model was refused before dispatch.");
            var output=0;
            if(!embedding)
            {
                if(root.TryGetProperty("stream",out var streaming) && streaming.ValueKind==JsonValueKind.True)
                    throw new InvalidOperationException("This validation records whole responses and does not stream.");
                if(!root.TryGetProperty("max_completion_tokens",out var cap) && !root.TryGetProperty("max_tokens",out cap) ||
                    !cap.TryGetInt32(out output) || output is <1 or >4096)
                    throw new InvalidOperationException("A missing or unplanned output-token cap was refused before dispatch.");
                foreach(var message in root.GetProperty("messages").EnumerateArray())
                    if(message.TryGetProperty("content",out var content) && content.ValueKind is not (JsonValueKind.String or JsonValueKind.Null) &&
                        (content.ValueKind!=JsonValueKind.Array || content.EnumerateArray().Any(part=>
                            !part.TryGetProperty("type",out var type) || type.GetString()!="text" ||
                            !part.TryGetProperty("text",out var value) || value.ValueKind!=JsonValueKind.String)))
                        throw new InvalidOperationException("Only planned text input can use this cost bound.");
            }
            // R9-REPLAY: a request the recordings hold gets its recorded reply, before the pace and the reservation: it is
            // neither paced nor reserved nor sent. A miss in a dry replay is refused here; in a live replay it goes on.
            if(replay is not null)
            {
                var text=Encoding.UTF8.GetString(bytes);
                // A routed judge or editor request is never answered from the recordings (JudgeRoute); a dry replay still refuses it below.
                if(!routed && replay.TryReply(role,text,out var recorded))
                {
                    budget.Record(new { phase="replayed",role,request=Redact(text),response=Redact(recorded) });
                    return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                    { Content=new StringContent(recorded,Encoding.UTF8,"application/json"),RequestMessage=request };
                }
                if(replay.Misses==ReplayMisses.Fail)
                {
                    budget.Record(new { phase="replay-miss",role,request=Redact(text) });
                    throw new InvalidOperationException("A dry replay has no recorded reply for this request; nothing was sent.");
                }
            }
            // The machine-wide pace first (it may wait, or refuse past its day cap), then the campaign's reservation, so a
            // call the pace refuses is neither sent nor reserved.
            using var admitted=pace is null?null:await pace.AdmitAsync(cancellationToken).ConfigureAwait(false);
            var reserved=budget.Reserve(role,embedding,bytes.Length,output);
            var started=System.Diagnostics.Stopwatch.StartNew();
            string Redact(string value)=>value.Replace(apiKey,"[REDACTED]",StringComparison.Ordinal);
            // Keep the actual capped request before awaiting the provider: an interrupted process
            // may never reach either completion branch, while its durable cost reservation remains.
            budget.Record(new { phase="admitted",role,attempt=reserved.Attempt,reservedUsd=reserved.Usd,
                requestedOutputTokens=output,atUtc=DateTimeOffset.UtcNow,request=Redact(Encoding.UTF8.GetString(bytes)) });
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(requestTimeout);
            try
            {
                var response=await base.SendAsync(request,timeout.Token).ConfigureAwait(false);
                var body=await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                budget.Answered((int)response.StatusCode);
                pace?.Answered((int)response.StatusCode,response.Headers.RetryAfter?.Delta);
                budget.Record(new { phase="completed",role,attempt=reserved.Attempt,reservedUsd=reserved.Usd,ms=started.ElapsedMilliseconds,
                    status=(int)response.StatusCode,request=Redact(Encoding.UTF8.GetString(bytes)),response=Redact(body) });
                if((int)response.StatusCode==200) replay?.Answered(Encoding.UTF8.GetString(bytes),body);
                return response;
            }
            catch(Exception error)
            {
                budget.Record(new { phase="failed",role,attempt=reserved.Attempt,reservedUsd=reserved.Usd,ms=started.ElapsedMilliseconds,
                    error=error.GetType().Name,request=Redact(Encoding.UTF8.GetString(bytes)) });
                // A timeout surfaces as HttpClient's does (a TaskCanceledException over a TimeoutException), so the scenario
                // tool records a timed-out answer and goes on; a cancellation by the caller is rethrown as it came.
                if(error is OperationCanceledException && timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
                    throw new TaskCanceledException($"The request timed out after {requestTimeout.TotalSeconds:0.###} s (the pace's wait not counted).",
                        new TimeoutException($"No reply within {requestTimeout.TotalSeconds:0.###} s."));
                throw;
            }
        }
    }

    private sealed class CampaignBudget : IDisposable
    {
        private readonly FileStream _writer;
        private readonly FileStream _lock;
        private readonly StreamWriter _campaign;
        private readonly StreamWriter _calls;
        private readonly object _gate=new();
        private decimal _reserved;
        private int _chat,_embedding,_refusedInARow;
        private readonly int _maximumChat,_maximumEmbedding;

        public CampaignBudget(string campaignPath,string callsPath,bool fullScenario)
        {
            _maximumChat=ChatAttemptLimit();
            _maximumEmbedding=CampaignEmbeddingAttempts;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(campaignPath))!);
            // One writer per campaign on every platform. FileShare.None is an exclusive lock on Windows and on Unix (an
            // exclusive flock); the campaign file itself stays readable (FileShare.Read), which on Unix is only a shared
            // lock and let a second process open it for writing (found by CI on Linux).
            _writer=new FileStream(campaignPath+".writer",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
            _lock=new FileStream(campaignPath,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.Read);
            using(var reader=new StreamReader(_lock,Encoding.UTF8,leaveOpen:true))
            {
                while(reader.ReadLine() is { } line)
                {
                    using var entry=JsonDocument.Parse(line);
                    var root=entry.RootElement;
                    if(root.GetProperty("version").GetString()!="identity-budget/1") throw new InvalidDataException("Unknown campaign budget format.");
                    var cost=root.GetProperty("usd").GetDecimal();
                    if(cost is <=0 or >1) throw new InvalidDataException("Invalid persisted inference reservation.");
                    _reserved+=cost;
                    if(root.GetProperty("embedding").GetBoolean()) _embedding++; else _chat++;
                }
            }
            _lock.Seek(0,SeekOrigin.End);
            _campaign=new StreamWriter(_lock,new UTF8Encoding(false),leaveOpen:true) { AutoFlush=true };
            _calls=new StreamWriter(callsPath,append:false) { AutoFlush=true };
        }

        public bool Exhausted { get; private set; }
        public string? ProviderStop { get; private set; }
        public object Summary { get { lock(_gate) return new { reservedUsd=_reserved,maximumUsd=CampaignMaximumUsd,
            chatHttpAttempts=_chat,embeddingHttpAttempts=_embedding,exhausted=Exhausted,providerStop=ProviderStop,
            billedCost="Not an account invoice; conservative reservations at the recorded published list rates" }; } }

        public (int Attempt,decimal Usd) Reserve(string role,bool embedding,int requestBytes,int outputTokens)
        {
            lock(_gate)
            {
                if(ProviderStop is not null) throw new InvalidOperationException(ProviderStop+"; no request was sent.");
                var inputBound=requestBytes+4096;
                var usd=(inputBound*(embedding?0.01m:0.15m)+outputTokens*0.50m)/1_000_000m;
                if(_reserved+usd>CampaignMaximumUsd || (embedding?_embedding>=_maximumEmbedding:_chat>=_maximumChat))
                {
                    Exhausted=true;
                    throw new InvalidOperationException("The persistent identity campaign reached its inference budget; no request was sent.");
                }
                _campaign.WriteLine(JsonSerializer.Serialize(new { version="identity-budget/1",role,embedding,usd,
                    requestBytes,inputTokenBound=inputBound,outputTokens,atUtc=DateTimeOffset.UtcNow }));
                _lock.Flush(flushToDisk:true); // a lost reply or process restart cannot silently reuse this reservation
                _reserved+=usd;
                if(embedding) _embedding++; else _chat++;
                return(_chat+_embedding,usd);
            }
        }

        /// <summary>A refusal (429 or 403) counts towards the stop; a success resets the count; other answers leave it.</summary>
        public void Answered(int status)
        {
            lock(_gate)
            {
                if(status is 429 or 403)
                {
                    if(++_refusedInARow>=ProviderRefusalStop && ProviderStop is null)
                    {
                        ProviderStop=$"the provider refused {_refusedInARow} calls in a row (last HTTP {status})";
                        Exhausted=true;
                    }
                }
                else if(status is >=200 and <300) _refusedInARow=0;
            }
        }

        public void Record(object entry)
        {
            lock(_gate)
            {
                _calls.WriteLine(JsonSerializer.Serialize(entry));
                if(_calls.BaseStream is FileStream file) file.Flush(flushToDisk:true);
            }
        }
        public void Dispose() { _calls.Dispose(); _campaign.Dispose(); _lock.Dispose(); _writer.Dispose(); }
    }
}
