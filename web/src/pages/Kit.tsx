import { useState } from "react";
import { useDocumentTitle } from "../app/use-document-title";
import { ClientIcon } from "../components/client-icons";
import { FloatingNote, Segmented, Slider, Stepper, Switch, TextField } from "../components/controls";
import { Dialog } from "../components/dialog";
import {
  ArchiveDoodle,
  BinDoodle,
  BlobDoodle,
  BlockDoodle,
  BrandDoodle,
  BubblesDoodle,
  ChevronDoodle,
  ClockDoodle,
  CopyDoodle,
  CrossDoodle,
  DecisionDoodle,
  DoneDoodle,
  DotsDoodle,
  ErrorDoodle,
  FileDoodle,
  FolderDoodle,
  GearDoodle,
  GitHubDoodle,
  InfoDoodle,
  KeyDoodle,
  LessonDoodle,
  LockDoodle,
  MinusDoodle,
  MissingDoodle,
  MoonDoodle,
  NotebookDoodle,
  PencilDoodle,
  PlusDoodle,
  PullDoodle,
  PulseDoodle,
  ReferenceDoodle,
  RefreshDoodle,
  RestartDoodle,
  RummageDoodle,
  ScreenDoodle,
  SearchDoodle,
  SpinnerDoodle,
  StarDoodle,
  SunDoodle,
  TeacupDoodle,
  TickDoodle,
  WarningDoodle,
  WaveDoodle,
} from "../components/doodles";
import {
  CardHeading,
  Chip,
  EmptyState,
  Encircle,
  IconButton,
  InkBar,
  PaperCard,
  PaperHint,
  PathText,
  SketchButton,
  Stamp,
  TextButton,
  Unfold,
} from "../components/pen";
import { Bubble, MoreMenu, Tip } from "../components/popover";
import { Prose } from "../components/prose";
import { copy } from "../copy";

const text = copy.kit;

/** Every hand-drawn piece on one sheet, to check them by eye. Only routed in development builds. */
export function Kit() {
  useDocumentTitle(text.title);
  // Bumped to redraw the animated marks.
  const [round, setRound] = useState(0);
  const [on, setOn] = useState(true);
  const [segment, setSegment] = useState<"generic" | "cloudflare">("generic");
  const [level, setLevel] = useState(0.8);
  const [count, setCount] = useState(5);
  const [note, setNote] = useState(false);
  const [unfolded, setUnfolded] = useState(false);
  const [turned, setTurned] = useState(false);
  const [asking, setAsking] = useState(false);

  return (
    <>
      <h1 className="m-0 font-serif text-3xl font-semibold">{text.heading}</h1>
      <p className="mt-3 max-w-prose text-ink-soft">{text.intro}</p>
      <div className="mt-10 grid gap-10 desk:grid-cols-2">
        <PaperCard>
          <CardHeading>{text.card}</CardHeading>
          <p className="m-0 text-ink-soft">{text.cardBody}</p>
        </PaperCard>
        <PaperCard fasten="clip">
          <CardHeading>{text.clipCard}</CardHeading>
          <p className="m-0 text-ink-soft">{text.clipBody}</p>
        </PaperCard>
        <PaperCard tone="warn" fasten="pin">
          <CardHeading tone="warn">{text.warnCard}</CardHeading>
          <p className="m-0 text-amber-ink">{text.warnBody}</p>
        </PaperCard>
        <PaperCard tone="danger" fasten="pin">
          <CardHeading tone="danger">{text.dangerCard}</CardHeading>
          <p className="m-0 text-rust">{text.dangerBody}</p>
        </PaperCard>
        <PaperCard tone="ok">
          <CardHeading tone="ok">{text.okCard}</CardHeading>
          <p className="m-0 text-forest-deep">{text.okBody}</p>
        </PaperCard>
        <PaperCard tone={turned ? "danger" : "plain"} fasten={turned ? "pin" : "none"}>
          <CardHeading tone={turned ? "danger" : "plain"}>{text.turnCard}</CardHeading>
          <p className="m-0 mb-4 text-ink-soft">{text.turnBody}</p>
          <SketchButton variant="secondary" size="sm" onClick={() => setTurned(!turned)}>
            {turned ? text.turnBack : text.turn}
          </SketchButton>
        </PaperCard>
        <PaperCard>
          <CardHeading>{text.tags}</CardHeading>
          <p className="m-0 mb-3 text-sm text-ink-soft">{text.tagsBody}</p>
          <div className="flex flex-wrap items-center gap-2">
            <span className="inline-flex items-center gap-1 rounded-sketch-soft border border-dashed border-pencil px-2 py-0.5 text-[12px] text-ink">
              <ScreenDoodle size={13} className="flex-none text-forest" />
              <span className="font-mono font-medium">workstation</span>
            </span>
            <span className="inline-flex items-center gap-1 rounded-sketch-soft border border-dashed border-pencil px-2 py-0.5 text-[12px] text-ink">
              <ClientIcon client="claude" tone="brand" size={13} />
              <span className="font-mono font-medium">claude</span>
              <span className="text-[11px] text-ink-muted">{copy.memory.persona.or}</span>
              <ClientIcon client="omp" tone="brand" size={13} />
              <span className="font-mono font-medium">omp</span>
            </span>
          </div>
        </PaperCard>
        <PaperCard>
          <CardHeading>{text.marks}</CardHeading>
          <ul key={round} className="m-0 flex list-none flex-col gap-3 p-0">
            <li className="flex items-center gap-2">
              <TickDoodle drawn /> {text.kept}
            </li>
            <li className="relative w-fit px-1 text-lg">
              18
              <Encircle />
            </li>
          </ul>
          <SketchButton variant="secondary" className="mt-4" onClick={() => setRound(round + 1)}>
            {text.redraw}
          </SketchButton>
        </PaperCard>
        <PaperCard>
          <CardHeading>{text.buttons}</CardHeading>
          <div className="flex flex-col gap-4">
            <div className="flex flex-wrap gap-3">
              <SketchButton>{text.primary}</SketchButton>
              <SketchButton variant="secondary">{text.secondary}</SketchButton>
              <SketchButton variant="danger">{text.danger}</SketchButton>
            </div>
            <div className="flex flex-wrap items-center gap-3">
              <SketchButton size="sm">{text.primary}</SketchButton>
              <SketchButton variant="secondary" size="sm">
                {text.secondary}
              </SketchButton>
              <SketchButton variant="danger" size="sm">
                {text.danger}
              </SketchButton>
            </div>
            <div className="flex flex-wrap items-center gap-5">
              <TextButton>{text.textButton}</TextButton>
              <TextButton tone="danger">{text.textDanger}</TextButton>
              <span className="flex items-center gap-1">
                <IconButton size="sm" label={text.remove} ink="muted">
                  <CrossDoodle size={10} />
                </IconButton>
                <IconButton label={text.copy} ink="muted">
                  <CopyDoodle />
                </IconButton>
                <IconButton size="lg" label={text.refresh} ink="forest">
                  <RefreshDoodle />
                </IconButton>
              </span>
            </div>
            <SketchButton variant="secondary" className="self-start" onClick={() => setAsking(true)}>
              {text.dialogOpen}
            </SketchButton>
          </div>
        </PaperCard>
        <PaperCard>
          <CardHeading>{text.icons}</CardHeading>
          <div className="flex flex-wrap items-center gap-4 text-ink">
            <BrandDoodle size={28} />
            <SunDoodle />
            <MoonDoodle />
            <NotebookDoodle />
            <GearDoodle />
            <SearchDoodle />
            <GitHubDoodle />
            <ScreenDoodle />
            <FileDoodle />
            <FolderDoodle />
            <ChevronDoodle />
            <InfoDoodle />
            <DotsDoodle />
            <PlusDoodle />
            <MinusDoodle />
            <StarDoodle />
            <BlobDoodle />
            <BubblesDoodle />
            <WaveDoodle />
          </div>
        </PaperCard>
        <PaperCard>
          <CardHeading>{text.marks2}</CardHeading>
          <div className="flex flex-wrap items-center gap-4">
            <DoneDoodle drawn />
            <MissingDoodle />
            <WarningDoodle />
            <ErrorDoodle />
            <RestartDoodle />
            <SpinnerDoodle />
            <span className="text-forest">
              <BlockDoodle />
            </span>
            <span className="text-pencil">
              <ArchiveDoodle off />
            </span>
            <ClockDoodle />
            <PullDoodle />
            <KeyDoodle />
            <LockDoodle />
            <PulseDoodle />
            <PencilDoodle />
            <BinDoodle />
          </div>
        </PaperCard>
        <PaperCard>
          <CardHeading>{text.popovers}</CardHeading>
          <div className="flex flex-wrap items-center gap-4">
            <span className="flex items-center gap-1.5">
              {text.tip}
              <Tip text={text.tip} name={text.popovers} />
            </span>
            <Bubble
              label={text.bubble}
              buttonClassName="cursor-pointer rounded-sketch border-pen border-ink-muted bg-sheet px-3 py-1 text-sm"
              className="w-64"
            >
              {(close) => (
                <div className="flex flex-col gap-3 text-sm">
                  <p className="m-0">{text.bubbleBody}</p>
                  <SketchButton size="sm" className="self-end" onClick={close}>
                    {text.bubbleDone}
                  </SketchButton>
                </div>
              )}
            </Bubble>
            <MoreMenu
              label={text.more}
              items={[
                { label: text.edit, icon: <PencilDoodle className="text-forest" />, onSelect: () => undefined },
                { label: text.remove, icon: <BinDoodle />, tone: "danger", onSelect: () => undefined },
              ]}
            />
          </div>
        </PaperCard>
        <PaperCard>
          <CardHeading>{text.controls}</CardHeading>
          <div className="flex flex-col gap-4">
            <div className="flex flex-wrap items-center gap-4">
              <Switch checked={on} label={text.switchLabel} onChange={setOn} />
              <Segmented
                label={text.segmentLabel}
                value={segment}
                options={[
                  { value: "generic", label: text.segments.generic },
                  { value: "cloudflare", label: text.segments.cloudflare },
                ]}
                onChange={setSegment}
              />
              <Stepper
                value={count}
                min={1}
                max={16}
                label={text.stepper}
                less={text.fewer}
                more={text.moreOne}
                onChange={setCount}
              />
            </div>
            <Slider
              value={level}
              label={text.sliderLabel}
              low={text.sliderLow}
              high={text.sliderHigh}
              mark={{ value: 0.8, label: text.sliderMark }}
              onChange={setLevel}
            />
            <TextField label={text.field} placeholder={text.fieldHint} problem={text.fieldProblem} />
            <PathText path={text.path} className="max-w-60" />
          </div>
        </PaperCard>
        <PaperCard>
          <CardHeading>{text.stamps}</CardHeading>
          <p className="m-0 mb-4 text-ink-soft">{text.stampBody}</p>
          <p key={round} className="m-0 flex flex-wrap items-center gap-4">
            <Stamp>{text.stampActive}</Stamp>
            <Stamp tone="amber">{text.stampPaused}</Stamp>
            <Stamp tone="amber" size="sm">
              {text.stampStale}
            </Stamp>
            <Stamp tone="rust" size="sm">
              {text.stampGone}
            </Stamp>
          </p>
        </PaperCard>
        <PaperCard>
          <CardHeading>{text.chips}</CardHeading>
          <p className="m-0 mb-4 text-ink-soft">{text.chipsBody}</p>
          <div className="flex flex-wrap gap-1.5">
            <Chip picked={on} onClick={() => setOn(!on)}>
              my-app
            </Chip>
            <Chip picked={!on} onClick={() => setOn(!on)}>
              home-server
            </Chip>
          </div>
        </PaperCard>
        <PaperCard>
          <CardHeading>{text.ink}</CardHeading>
          <p className="m-0 mb-4 text-ink-soft">{text.inkBody}</p>
          <div key={round} className="flex flex-col gap-3">
            {[0.9, 0.46, 0.12].map((value) => (
              <InkBar key={value} value={value} label={text.inkLevel(value)} className="w-40" />
            ))}
          </div>
        </PaperCard>
        <PaperCard>
          <CardHeading>{text.pageTypes}</CardHeading>
          <p className="m-0 flex items-center gap-5">
            <span className="flex items-center gap-1.5">
              <DecisionDoodle /> 决定
            </span>
            <span className="flex items-center gap-1.5">
              <LessonDoodle /> 教训
            </span>
            <span className="flex items-center gap-1.5">
              <ReferenceDoodle /> 参考
            </span>
          </p>
          <div className="mt-5 flex items-center gap-3">
            <RummageDoodle />
            <span className="font-hand text-2xl text-ink-soft">{text.rummage}</span>
          </div>
        </PaperCard>
        <PaperCard>
          <CardHeading>{text.unfold}</CardHeading>
          <div className="flex flex-col items-start gap-3">
            <TextButton onClick={() => setUnfolded(!unfolded)}>
              {unfolded ? text.unfoldClose : text.unfoldOpen}
            </TextButton>
            <Unfold open={unfolded}>
              <p className="m-0 text-sm text-ink-soft">{text.unfoldBody}</p>
            </Unfold>
            <div className="relative mt-1 inline-block pb-10">
              <span className="rounded-sketch border-pen border-pencil-soft px-2 py-0.5 text-xs text-ink-muted">
                {text.paperHintAnchor}
              </span>
              <PaperHint className="top-8 left-0">{text.paperHint}</PaperHint>
            </div>
          </div>
        </PaperCard>
        <PaperCard>
          <CardHeading>{text.note}</CardHeading>
          <SketchButton variant="secondary" onClick={() => setNote(!note)}>
            {note ? text.noteHide : text.noteShow}
          </SketchButton>
        </PaperCard>
        <PaperCard className="desk:col-span-2">
          <CardHeading>{text.prose}</CardHeading>
          <Prose text={text.proseSample} pages={new Map([["retrieval-two-stage", "检索采用双路召回再精排"]])} />
        </PaperCard>
      </div>
      <Dialog
        open={asking}
        title={text.dialogTitle}
        icon={<WarningDoodle className="text-amber" />}
        onDismiss={() => setAsking(false)}
        actions={
          <>
            <SketchButton variant="danger" size="sm" onClick={() => setAsking(false)}>
              {text.dialogLeave}
            </SketchButton>
            <SketchButton size="sm" data-autofocus onClick={() => setAsking(false)}>
              {text.dialogStay}
            </SketchButton>
          </>
        }
      >
        {text.dialogBody}
      </Dialog>
      <FloatingNote shown={note} label={text.noteLabel}>
        <PencilDoodle className="pen-sway text-amber" />
        <span className="flex-1 text-[15px]">{text.noteBody}</span>
        <SketchButton size="sm" onClick={() => setNote(false)}>
          {text.noteHide}
        </SketchButton>
      </FloatingNote>
      <h2 className="mt-14 font-serif text-xl font-semibold">{text.empty}</h2>
      <EmptyState picture={<TeacupDoodle />} message={text.emptyBody} />
      <p className="mt-10 font-hand text-4xl text-forest">{text.handwriting}</p>
    </>
  );
}
