import tailwindcss from "@tailwindcss/vite";
import react from "@vitejs/plugin-react";
import { readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";
import license from "rollup-plugin-license";
import { defineConfig, type Plugin } from "vite";

// Modern desktop browsers all support woff2; drop legacy woff/ttf fallbacks from KaTeX CSS to save ~870 KB in dist/.
const stripLegacyKatexFonts: Plugin = {
  name: "strip-legacy-katex-fonts",
  enforce: "pre",
  transform(code, id) {
    if (!id.endsWith("katex.min.css")) {
      return null;
    }
    return code.replace(/,url\(fonts\/[^)]+\.(?:woff|ttf)\) format\("(?:woff|truetype)"\)/g, "");
  },
};

const UI_BASE = "/ui";

// The port of the service the dev server forwards /api to, on 127.0.0.1. There is no default: a development page must
// never reach the service that holds real context by accident, so the port of a throwaway instance is named each time.
const servicePort = process.env.TACIT_SERVICE_PORT;

// Host names, beside localhost and IP addresses, that other devices may reach the dev server by, such as a machine's
// LAN or MagicDNS name: comma-separated, kept out of the repository in each developer's own environment.
const devHosts = (process.env.TACIT_DEV_HOSTS ?? "")
  .split(",")
  .map((host) => host.trim())
  .filter(Boolean);

// Packages that reach the build through a CSS @import, which the license plugin does not see.
const CSS_PACKAGES = ["tailwindcss"];

function cssPackage(name: string) {
  const folder = fileURLToPath(new URL(`./node_modules/${name}/`, import.meta.url));
  const manifest = JSON.parse(readFileSync(`${folder}package.json`, "utf-8")) as {
    version: string;
    license: string;
    homepage?: string;
  };
  return {
    name,
    version: manifest.version,
    license: manifest.license,
    homepage: manifest.homepage ?? null,
    licenseText: readFileSync(`${folder}LICENSE`, "utf-8"),
    noticeText: null,
  };
}

// Vendored third-party assets kept directly in src/assets/ (not installed as npm packages) so their notices stay in third-party.json.
const VENDORED_ASSETS = [
  {
    name: "@lobehub/icons-static-svg (vendored client SVGs)",
    version: "1.107.0",
    license: "MIT",
    homepage: "https://github.com/lobehub/lobe-icons",
    licenseText: readFileSync(fileURLToPath(new URL("./third-party/lobe-icons.LICENSE", import.meta.url)), "utf-8"),
    noticeText: null,
  },
];

// The packages that end up in the build, with their license texts, for the release's third-party notices. Written beside
// dist rather than inside it, so the service does not serve it as part of the interface.
const thirdParty = license({
  thirdParty: {
    allow: {
      test: "(MIT OR Apache-2.0 OR ISC OR BSD-2-Clause OR BSD-3-Clause OR 0BSD OR OFL-1.1)",
      failOnUnlicensed: true,
      failOnViolation: true,
    },
    output: {
      file: fileURLToPath(new URL("./licenses/third-party.json", import.meta.url)),
      template: (dependencies) =>
        JSON.stringify(
          [
            ...dependencies.map((dependency) => ({
              name: dependency.name,
              version: dependency.version,
              license: dependency.license,
              homepage: dependency.homepage,
              licenseText: dependency.licenseText,
              noticeText: dependency.noticeText,
            })),
            ...CSS_PACKAGES.map(cssPackage),
            ...VENDORED_ASSETS,
          ],
          null,
          2,
        ),
    },
  },
});

export default defineConfig(({ command }) => {
  if (command === "serve" && !servicePort) {
    throw new Error(
      "Set TACIT_SERVICE_PORT to the port of a development TacitContext instance, for example " +
        "`TACIT_SERVICE_PORT=18990 bun run dev`. See docs/development.md for starting one with its own TACIT_HOME.",
    );
  }
  return {
    base: `${UI_BASE}/`,
    resolve: {
      alias: {
        "@": fileURLToPath(new URL("./src", import.meta.url)),
      },
    },
    plugins: [stripLegacyKatexFonts, react(), tailwindcss(), thirdParty],
    build: {
      chunkSizeWarningLimit: 600,
      rolldownOptions: {
        output: {
          codeSplitting: {
            groups: [
              {
                name: "vendor-react",
                test: /[\\/]node_modules[\\/](react|react-dom|scheduler|react-router|@tanstack|clsx|tailwind-merge|class-variance-authority)[\\/]/,
                priority: 40,
              },
              {
                name: "vendor-ui",
                test: /[\\/]node_modules[\\/](@base-ui|lucide-react|sonner)[\\/]/,
                priority: 35,
              },
              {
                name: "vendor-motion",
                test: /[\\/]node_modules[\\/](motion|motion-dom|motion-utils|@number-flow)[\\/]/,
                priority: 30,
              },
              {
                name: "vendor-charts",
                test: /[\\/]node_modules[\\/](recharts|d3-|victory-vendor|decimal\.js-light|eventemitter3)/,
                priority: 20,
              },
              {
                name: "vendor-markdown",
                test: /[\\/]node_modules[\\/](react-markdown|remark-|rehype-|mdast-|micromark|hast-|unist-|vfile|property-information|space-separated-tokens|comma-separated-tokens|devlop|decode-named-character-reference|character-entities)/,
                priority: 15,
              },
            ],
          },
        },
      },
    },
    server: {
      allowedHosts: devHosts,
      proxy: {
        "/api": {
          target: `http://127.0.0.1:${servicePort}`,
          // The service refuses Host names other than loopback names, so the Host header is the target's.
          changeOrigin: true,
          // The service refuses any request that carries an Origin header which is not its own, and the dev page's Origin is not.
          configure: (proxy) => {
            proxy.on("proxyReq", (proxyReq) => {
              proxyReq.removeHeader("origin");
            });
          },
        },
      },
    },
  };
});
