import { useEffect } from "react";
import { copy } from "@/copy";

export function useDocumentTitle(pageTitle: string): void {
  useEffect(() => {
    document.title = pageTitle ? `${pageTitle} · ${copy.brand}` : copy.brand;
  }, [pageTitle]);
}
