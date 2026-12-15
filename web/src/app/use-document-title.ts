import { useEffect } from "react";
import { copy } from "@/copy";

export function useDocumentTitle(pageTitle: string, active = true): void {
  useEffect(() => {
    if (!active) return;
    document.title = pageTitle ? `${pageTitle} · ${copy.brand}` : copy.brand;
  }, [pageTitle, active]);
}
