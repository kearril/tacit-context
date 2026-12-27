import { copy } from "@/copy";
import type { Problem } from "./draft";

export function problemMessage(problem: Problem | undefined): string | null {
  if (!problem) {
    return null;
  }
  switch (problem.kind) {
    case "required":
      return copy.settings.problems.required;
    case "range":
      return copy.settings.problems.range(problem.min, problem.max);
    case "decimalRange":
      return copy.settings.problems.decimalRange(problem.min, problem.max);
    case "url":
      return copy.settings.problems.url;
    case "clientName":
      return copy.settings.problems.clientName;
    case "duplicateName":
      return copy.settings.problems.duplicateName;
    case "sharedFile":
      return copy.settings.problems.sharedFile;
    case "server":
      return problem.message;
  }
}
