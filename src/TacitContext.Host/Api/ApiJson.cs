using System.Text.Json.Serialization;
using TacitContext.Core;
using TacitContext.Core.Search;
using TacitContext.Core.Service;
using TacitContext.Core.Settings;
using TacitContext.Core.Transcripts;

namespace TacitContext.Host.Api;

// Source-generated contracts of the HTTP API (no reflection under trimming); the CLI reads its replies with them too.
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
[JsonSerializable(typeof(ShutdownReply))]
[JsonSerializable(typeof(RawSearchBody))]
[JsonSerializable(typeof(RawFindBody))]
[JsonSerializable(typeof(RawLocateBody))]
[JsonSerializable(typeof(RawSessionHeader))]
[JsonSerializable(typeof(RawSearchReply))]
[JsonSerializable(typeof(PersonaReply))]
[JsonSerializable(typeof(DomainRules))]
[JsonSerializable(typeof(WorkstreamsReply))]
[JsonSerializable(typeof(WorkstreamItem))]
[JsonSerializable(typeof(WorkstreamDocument))]
[JsonSerializable(typeof(WorkstreamStatusBody))]
[JsonSerializable(typeof(PagesReply))]
[JsonSerializable(typeof(PageDocument))]
[JsonSerializable(typeof(RawSessionsReply))]
[JsonSerializable(typeof(RawLines))]
[JsonSerializable(typeof(RawOutline))]
[JsonSerializable(typeof(RawOutlineTurn))]
// Query parameters: the OpenAPI document reads their schemas from this context too, and a trimmed release has no other.
[JsonSerializable(typeof(bool?))]
[JsonSerializable(typeof(int?))]
[JsonSerializable(typeof(string))]
internal sealed partial class ApiJson : JsonSerializerContext;
