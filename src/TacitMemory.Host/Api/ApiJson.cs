using System.Text.Json.Serialization;
using TacitMemory.Core;
using TacitMemory.Core.Service;
using TacitMemory.Core.Settings;
using TacitMemory.Core.Transcripts;
using TacitMemory.Core.Writing;

namespace TacitMemory.Host.Api;

// Source-generated contracts of the v2 API (no reflection under trimming); the CLI reads its replies with them too.
[JsonSerializable(typeof(ApiFailure))]
[JsonSerializable(typeof(TacitStatus))]
[JsonSerializable(typeof(ProbeReply))]
[JsonSerializable(typeof(ModelDraft))]
[JsonSerializable(typeof(ReindexReply))]
[JsonSerializable(typeof(SyncBody))]
[JsonSerializable(typeof(SyncReply))]
[JsonSerializable(typeof(ScanBody))]
[JsonSerializable(typeof(TranscriptScan))]
[JsonSerializable(typeof(ClearRawBody))]
[JsonSerializable(typeof(RawClearResult))]
[JsonSerializable(typeof(LatestRelease))]
[JsonSerializable(typeof(ServiceLogDays))]
[JsonSerializable(typeof(ServiceLogDay))]
[JsonSerializable(typeof(SettingsDocument))]
[JsonSerializable(typeof(SettingsBody))]
[JsonSerializable(typeof(SettingsSaved))]
[JsonSerializable(typeof(RestartReply))]
[JsonSerializable(typeof(PageSearchBody))]
[JsonSerializable(typeof(PageSearchReply))]
[JsonSerializable(typeof(RawSearchBody))]
[JsonSerializable(typeof(RawSearchReply))]
[JsonSerializable(typeof(PersonaReply))]
[JsonSerializable(typeof(DomainRules))]
[JsonSerializable(typeof(WorkstreamsReply))]
[JsonSerializable(typeof(WorkstreamDocument))]
[JsonSerializable(typeof(WorkstreamBody))]
[JsonSerializable(typeof(PagesReply))]
[JsonSerializable(typeof(PageDocument))]
[JsonSerializable(typeof(RawSessionsReply))]
[JsonSerializable(typeof(RawLines))]
[JsonSerializable(typeof(WriteResult))]
[JsonSerializable(typeof(ActivityDays))]
[JsonSerializable(typeof(ActivityDay))]
// Query parameters: the OpenAPI document reads their schemas from this context too, and a trimmed release has no other.
[JsonSerializable(typeof(bool?))]
[JsonSerializable(typeof(int?))]
[JsonSerializable(typeof(string))]
internal sealed partial class ApiJson : JsonSerializerContext;
