import { zh } from "./zh";

export const copy = zh;

export function clientDisplayName(client: string): string {
  return copy.clients.names[client] ?? client;
}
