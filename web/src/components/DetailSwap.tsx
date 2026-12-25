import { AnimatePresence, useIsPresent } from "motion/react";
import * as m from "motion/react-m";
import type { ReactNode } from "react";
import { VIEW_SWAP_ENTER, VIEW_SWAP_EXIT, VIEW_SWAP_FROM } from "@/lib/motion";

function DetailSwapLayer({ children }: { readonly children: ReactNode }) {
  const isPresent = useIsPresent();
  return (
    <m.div
      initial={VIEW_SWAP_FROM}
      animate={{ opacity: 1, y: 0 }}
      exit={{ opacity: 0, transition: VIEW_SWAP_EXIT }}
      transition={VIEW_SWAP_ENTER}
      aria-hidden={!isPresent}
      inert={!isPresent}
      className="col-start-1 row-start-1 flex w-full min-w-0 flex-col gap-6"
    >
      {children}
    </m.div>
  );
}

/** Cross-fades swapped panel content in place: outgoing fades out while incoming rises 16px. */
export function DetailSwap({ swapKey, children }: { readonly swapKey: string; readonly children: ReactNode }) {
  return (
    <div className="grid w-full min-w-0 grid-cols-[minmax(0,1fr)]">
      <AnimatePresence initial={false} mode="sync">
        <DetailSwapLayer key={swapKey}>{children}</DetailSwapLayer>
      </AnimatePresence>
    </div>
  );
}
