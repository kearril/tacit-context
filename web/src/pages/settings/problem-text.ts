import { copy } from "../../copy";
import type { Problem, Problems } from "./draft";

const text = copy.settings.problems;

/** What to say under a field about its problem. */
export function problemText(problem: Problem): string {
  switch (problem.kind) {
    case "required":
      return text.required;
    case "range":
      return text.range(problem.min, problem.max);
    case "url":
      return text.url;
    case "clientName":
      return text.clientName;
    case "duplicateName":
      return text.duplicateName;
    case "sharedFile":
      return text.sharedFile;
    case "server":
      return copy.settings.serviceSaid(problem.message);
  }
}

/** What to say about the field at a path, or null when it is fine. */
export function problemAt(problems: Problems, path: string): string | null {
  const problem = problems[path];
  return problem ? problemText(problem) : null;
}
