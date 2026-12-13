import { Monitor, Moon, Sun } from "lucide-react";
import { ToggleGroup, ToggleGroupItem } from "@/components/ui/toggle-group";
import { Tooltip, TooltipContent, TooltipTrigger } from "@/components/ui/tooltip";
import { copy } from "@/copy";
import { type ThemeMode, useTheme } from "@/lib/theme";

const MODES: readonly { readonly value: ThemeMode; readonly label: string; readonly icon: typeof Sun }[] = [
  { value: "light", label: copy.theme.light, icon: Sun },
  { value: "dark", label: copy.theme.dark, icon: Moon },
  { value: "system", label: copy.theme.system, icon: Monitor },
];

export function ThemeToggle() {
  const { mode, setMode } = useTheme();
  return (
    <ToggleGroup
      aria-label={copy.theme.label}
      value={[mode]}
      onValueChange={(values) => {
        const next = values[0] as ThemeMode | undefined;
        if (next) {
          setMode(next);
        }
      }}
      size="sm"
      variant="outline"
      className="w-full"
    >
      {MODES.map(({ value, label, icon: Icon }) => (
        <Tooltip key={value}>
          <TooltipTrigger
            render={
              <ToggleGroupItem value={value} aria-label={label} className="flex-1">
                <Icon className="size-3.5" />
              </ToggleGroupItem>
            }
          />
          <TooltipContent side="top">{label}</TooltipContent>
        </Tooltip>
      ))}
    </ToggleGroup>
  );
}
