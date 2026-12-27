type KatexModule = typeof import("katex");

let katexInstance: KatexModule | null = null;
let katexLoadPromise: Promise<KatexModule> | null = null;

const MATH_SIGNAL_RE = /[\\^_{}=<>±×÷∑∫√α-ωΑ-Ωa-zA-Z]/;
const CURRENCY_FRAGMENT_RE = /^\d+(?:[.,]\d+)?\s*(?:[-–—~]|to|到|至)?$/i;

/**
 * Guards against currency false positives such as "$10 to $20" matched by single-dollar inline math.
 * Follows Pandoc/GitHub rules: no leading/trailing space inside `$...$`, and must contain math symbols or letters.
 */
export function isLikelyInlineMath(value: string): boolean {
  if (!value || /^\s|\s$/.test(value)) {
    return false;
  }
  if (CURRENCY_FRAGMENT_RE.test(value)) {
    return false;
  }
  return MATH_SIGNAL_RE.test(value);
}

export function getLoadedKatex(): KatexModule | null {
  return katexInstance;
}

export function loadKatex(): Promise<KatexModule> {
  if (katexInstance) {
    return Promise.resolve(katexInstance);
  }
  if (!katexLoadPromise) {
    katexLoadPromise = Promise.all([import("katex"), import("katex/dist/katex.min.css")])
      .then(([mod]) => {
        const resolved = ("default" in mod ? mod.default : mod) as KatexModule;
        katexInstance = resolved;
        return resolved;
      })
      .catch((err) => {
        katexLoadPromise = null;
        throw err;
      });
  }
  return katexLoadPromise;
}

export function renderMathHtml(katex: KatexModule, expression: string, displayMode: boolean): string {
  return katex.renderToString(expression, {
    displayMode,
    throwOnError: false,
    strict: false,
    trust: false,
  });
}
