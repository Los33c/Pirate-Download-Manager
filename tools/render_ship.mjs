// Renders ship.frag with the installed Chrome into ship.png and ship-small.png: node tools/render_ship.mjs [size]
import fs from "fs"; import os from "os"; import path from "path"; import { spawn } from "child_process";
const dir = import.meta.dirname, size = +(process.argv[2] ?? 2048), tmp = fs.mkdtempSync(path.join(os.tmpdir(), "ship"));
const out = process.env.SHIP_OUT ?? dir;
const chrome = process.env.CHROME ?? "C:/Program Files/Google/Chrome/Application/chrome.exe";
const c = spawn(chrome, [`--user-data-dir=${tmp}`, "--remote-debugging-pipe", "--headless=new", "--use-angle=gl", "--no-first-run", "about:blank"], { stdio: ["ignore", "ignore", "ignore", "pipe", "pipe"] });
let id = 0, buf = ""; const wait = {};
c.stdio[4].on("data", (d) => { buf += d; for (let i; (i = buf.indexOf("\0")) >= 0; ) { const m = JSON.parse(buf.slice(0, i)); buf = buf.slice(i + 1); wait[m.id]?.(m); } });
const cmd = (method, params = {}, sessionId) => new Promise((ok, no) => { const n = ++id; wait[n] = (m) => (m.error ? no(new Error(m.error.message)) : ok(m.result)); c.stdio[3].write(JSON.stringify({ id: n, method, params, sessionId }) + "\0"); });

// Small tiles, so the graphics driver never sees one long job.
const page = async (src, size, small) => {
  const cv = document.createElement("canvas"); cv.width = cv.height = size;
  const g = cv.getContext("webgl2", { preserveDrawingBuffer: true }); const pr = g.createProgram();
  for (const [t, s] of [[g.VERTEX_SHADER, "#version 300 es\nvoid main(){gl_Position=vec4(vec2(gl_VertexID%2,gl_VertexID/2)*4.-1.,0,1);}"], [g.FRAGMENT_SHADER, src]]) {
    const sh = g.createShader(t); g.shaderSource(sh, s); g.compileShader(sh);
    if (!g.getShaderParameter(sh, g.COMPILE_STATUS)) throw new Error(g.getShaderInfoLog(sh)); g.attachShader(pr, sh);
  }
  g.linkProgram(pr); if (!g.getProgramParameter(pr, g.LINK_STATUS)) throw new Error("link: " + g.getProgramInfoLog(pr)); g.useProgram(pr);
  g.uniform2f(g.getUniformLocation(pr, "res"), size, size); g.uniform1f(g.getUniformLocation(pr, "small"), small);
  g.enable(g.SCISSOR_TEST); const px = new Uint8Array(4), T = 64;
  for (let y = 0; y < size; y += T) for (let x = 0; x < size; x += T) { g.scissor(x, y, T, T); g.drawArrays(g.TRIANGLES, 0, 3); g.readPixels(x, y, 1, 1, g.RGBA, g.UNSIGNED_BYTE, px); }
  if (g.isContextLost()) throw new Error("graphics context lost");
  return cv.toDataURL("image/png");
};
try {
  const { targetId } = await cmd("Target.createTarget", { url: "about:blank" });
  const { sessionId } = await cmd("Target.attachToTarget", { targetId, flatten: true });
  const src = fs.readFileSync(path.join(dir, "ship.frag"), "utf8");
  for (const [name, small] of [["ship", 0], ["ship-small", 1]]) {
    const r = await cmd("Runtime.evaluate", { expression: `(${page})(${JSON.stringify(src)},${small ? size / 2 : size},${small})`, awaitPromise: true, returnByValue: true }, sessionId);
    if (r.exceptionDetails) throw new Error(r.exceptionDetails.exception?.description);
    fs.writeFileSync(path.join(out, name + ".png"), Buffer.from(r.result.value.split(",")[1], "base64"));
  }
} catch (e) { console.error(e.message); process.exitCode = 1; }
c.on("exit", () => fs.rmSync(tmp, { recursive: true, force: true, maxRetries: 10, retryDelay: 200 }));
c.kill();
