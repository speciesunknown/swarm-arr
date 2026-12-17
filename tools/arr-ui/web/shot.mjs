// Takes a screenshot of the page, headless, with the Edge or Chrome already installed (playwright-core downloads none).
//
//   node shot.mjs URL OUT.png [--click TEXT]... [--width N] [--height N] [--wait MS]
//
// Each --click clicks the first visible element with that text, in order, then waits for the page to settle.
// Prints what the page logged as errors, and exits 1 if there were any.
import { chromium } from "playwright-core";

const args = process.argv.slice(2);
const [url, out] = args;
if (!url || !out) {
  console.error("usage: node shot.mjs URL OUT.png [--click TEXT]... [--width N] [--height N] [--wait MS]");
  process.exit(2);
}
const clicks = [];
let width = 1500, height = 900, wait = 1500;
for (let i = 2; i < args.length; i++) {
  const value = args[++i];
  if (args[i - 1] === "--click") clicks.push(value);
  else if (args[i - 1] === "--width") width = Number(value);
  else if (args[i - 1] === "--height") height = Number(value);
  else if (args[i - 1] === "--wait") wait = Number(value);
  else {
    console.error(`unknown argument ${args[i - 1]}`);
    process.exit(2);
  }
}

async function launch() {
  for (const channel of process.platform === "win32" ? ["msedge", "chrome"] : ["chrome", "msedge", "chromium"]) {
    try {
      return await chromium.launch({ channel, headless: true });
    } catch {
      // try the next
    }
  }
  throw new Error("no Edge or Chrome found: install one, or run npx playwright install chromium");
}

const browser = await launch();
const errors = [];
try {
  const page = await browser.newPage({ viewport: { width, height } });
  page.on("pageerror", (e) => errors.push(e.message));
  page.on("console", (m) => m.type() === "error" && errors.push(m.text()));
  await page.goto(url, { waitUntil: "networkidle" });
  await page.waitForTimeout(wait);
  for (const text of clicks) {
    await page.getByText(text, { exact: false }).filter({ visible: true }).first().click();
    await page.waitForLoadState("networkidle");
    await page.waitForTimeout(wait);
  }
  await page.screenshot({ path: out });
  console.log(out);
} finally {
  await browser.close();
}
for (const e of errors) console.error(`page error: ${e}`);
process.exit(errors.length > 0 ? 1 : 0);
