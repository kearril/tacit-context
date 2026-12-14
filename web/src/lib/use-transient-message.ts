import { useCallback, useEffect, useRef, useState } from "react";

/** Holds a temporary status message and clears previous timers on replacement or unmount. */
export function useTransientMessage(): {
  readonly message: string | null;
  readonly show: (text: string, durationMs?: number) => void;
  readonly clear: () => void;
} {
  const [message, setMessage] = useState<string | null>(null);
  const timerRef = useRef<ReturnType<typeof setTimeout> | null>(null);

  const clear = useCallback(() => {
    if (timerRef.current !== null) {
      clearTimeout(timerRef.current);
      timerRef.current = null;
    }
    setMessage(null);
  }, []);

  const show = useCallback((text: string, durationMs = 2500) => {
    if (timerRef.current !== null) {
      clearTimeout(timerRef.current);
    }
    setMessage(text);
    timerRef.current = setTimeout(() => {
      timerRef.current = null;
      setMessage(null);
    }, durationMs);
  }, []);

  useEffect(
    () => () => {
      if (timerRef.current !== null) {
        clearTimeout(timerRef.current);
      }
    },
    [],
  );

  return { message, show, clear };
}
