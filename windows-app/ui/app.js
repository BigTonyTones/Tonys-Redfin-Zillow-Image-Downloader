"use strict";
// Draws the app's interface. All file, network and browser work is done by MainForm.cs;
// the two sides talk through postMessage. Listing text comes from the web, so it is only ever set as textContent.

const $ = (id) => document.getElementById(id);
const host = window.chrome.webview;
const send = (type, extra = {}) => host.postMessage({ type, ...extra });

const state = {
  properties: [], selected: null, sort: { key: "name", dir: -1 },
  view: "library", hasPage: false, photoHost: "", photoIndex: 0,
};

// ---- Filters and list ----------------------------------------------------------------------

const money = (n) => (n >= 1e6 ? `$${n / 1e6}M` : `$${n / 1e3}K`);
const prices = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 15, 20].map((n) => n * 1e5);
const fill = (id, values, label) => {
  $(id).append(new Option("Any", ""), ...values.map((v) => new Option(label(v), v)));
};
fill("f-min", prices, (v) => money(v) + "+");
fill("f-max", prices.slice(1), (v) => "≤" + money(v));
fill("f-sqft", [500, 750, 1000, 1250, 1500, 1750, 2000, 2500, 3000, 4000, 5000], (v) => v.toLocaleString("en-US") + "+");
fill("f-beds", [1, 2, 3, 4, 5], (v) => v + "+");
fill("f-baths", [1, 1.5, 2, 2.5, 3, 4], (v) => v + "+");

// Reads "$1.2M", "4,158" and "6bd" (older downloads) alike. Null when there is no number.
function toNumber(text) {
  const m = /([\d,]*\.?\d+)\s*([MK]\b)?/i.exec(text ?? "");
  if (!m) return null;
  const unit = (m[2] ?? "").toUpperCase();
  return parseFloat(m[1].replaceAll(",", "")) * (unit === "M" ? 1e6 : unit === "K" ? 1e3 : 1);
}
const shown = (text) => (!text || text === "N/A" ? "—" : text);
const count = (text) => shown(text).replace(/\s*(bd|ba)$/i, "");

function visibleProperties() {
  const words = $("search").value.trim().toLowerCase();
  const limit = (id) => ($(id).value === "" ? null : Number($(id).value));
  const atLeast = (value, min) => min === null || (value !== null && value >= min);
  const [min, max, sqft, beds, baths] = ["f-min", "f-max", "f-sqft", "f-beds", "f-baths"].map(limit);
  const { key, dir } = state.sort;

  return state.properties
    .filter((p) => p.name.toLowerCase().includes(words)
      && atLeast(p.num.price, min) && (max === null || (p.num.price !== null && p.num.price <= max))
      && atLeast(p.num.sqft, sqft) && atLeast(p.num.beds, beds) && atLeast(p.num.baths, baths))
    .sort((a, b) => {
      if (key === "name") return dir * a.name.localeCompare(b.name, undefined, { numeric: true });
      const [x, y] = [a.num[key], b.num[key]];
      if (x === null || y === null) return (x === null) - (y === null); // unknown values go last
      return dir * (x - y);
    });
}

function drawList() {
  const list = visibleProperties();
  $("rows").replaceChildren(...list.map((p) => {
    const row = document.createElement("tr");
    row.tabIndex = 0;
    row.dataset.name = p.name;
    row.setAttribute("aria-selected", p.name === state.selected);
    const d = p.details ?? {};
    for (const text of [p.name, shown(d.price), shown(d.sqft), count(d.beds), count(d.baths)]) {
      const cell = row.insertCell();
      cell.textContent = text;
      cell.title = text;
    }
    return row;
  }));
  const total = state.properties.length;
  $("count").textContent = list.length === total ? `${total} properties` : `${list.length} of ${total} shown`;
  $("list-empty").hidden = list.length > 0;
  $("list-empty").textContent = total === 0 ? "No properties yet. Download a listing to start." : "Nothing matches these filters.";
  for (const th of document.querySelectorAll("th")) {
    if (th.dataset.sort === state.sort.key) th.setAttribute("aria-sort", state.sort.dir > 0 ? "ascending" : "descending");
    else th.removeAttribute("aria-sort");
  }
}

// ---- One property ----------------------------------------------------------------------------

const current = () => state.properties.find((p) => p.name === state.selected);
const photoUrl = (p, image) => `${state.photoHost}${encodeURIComponent(p.name)}/${encodeURIComponent(image)}`;

function select(name) {
  state.selected = name;
  for (const row of $("rows").rows) row.setAttribute("aria-selected", row.dataset.name === name);
  drawProperty();
  $("library-view").scrollTop = 0;
}

function drawProperty() {
  const p = current();
  $("no-property").hidden = !!p;
  $("property").hidden = !p;
  if (!p) return;
  const d = p.details ?? {};
  $("p-name").textContent = p.name;
  $("p-price").textContent = shown(d.price);
  $("p-beds").textContent = count(d.beds);
  $("p-baths").textContent = count(d.baths);
  $("p-sqft").textContent = shown(d.sqft);
  $("p-description").textContent = d.description || "No details were saved for this property.";
  $("p-count").textContent = `${p.images.length} photos`;
  $("open-listing").disabled = !/^https?:/.test(d.url ?? "");
  $("gallery").replaceChildren(...p.images.map((image, i) => {
    const button = document.createElement("button");
    const img = document.createElement("img");
    img.loading = "lazy";
    img.src = photoUrl(p, image);
    img.alt = `Photo ${i + 1}`;
    button.append(img);
    button.onclick = () => openViewer(i);
    return button;
  }));
}

function openViewer(index) {
  showPhoto(index);
  $("viewer").showModal();
}
function showPhoto(index) {
  const p = current();
  if (!p || index < 0 || index >= p.images.length) return;
  state.photoIndex = index;
  $("v-img").src = photoUrl(p, p.images[index]);
  $("v-img").alt = `Photo ${index + 1}`;
  $("v-count").textContent = `Photo ${index + 1} of ${p.images.length}`;
  $("v-prev").disabled = index === 0;
  $("v-next").disabled = index === p.images.length - 1;
}

function confirmDelete() {
  const p = current();
  if (!p) return;
  ask("Delete this property?", `${p.name} and its ${p.images.length} photos will go to the Recycle Bin.`, "Delete", "danger",
    () => send("delete", { name: p.name }));
}

// ---- Views, dialogs and messages -----------------------------------------------------------------

function show(view) {
  state.view = view;
  $("library-view").hidden = view !== "library";
  $("browse-view").hidden = view !== "browse";
  $("tab-library").setAttribute("aria-selected", view === "library");
  $("tab-browse").setAttribute("aria-selected", view === "browse");
  placeBrowser();
}

// The real browser is a native control lying over #browser-slot, so it must be told where to be
// and must step aside whenever a dialog is open.
function placeBrowser() {
  const visible = state.view === "browse" && state.hasPage && !document.querySelector("dialog[open]");
  const r = $("browser-slot").getBoundingClientRect();
  send("browserBounds", { visible, x: r.x, y: r.y, width: r.width, height: r.height, scale: window.devicePixelRatio });
}
new ResizeObserver(placeBrowser).observe($("browser-slot"));
window.addEventListener("resize", placeBrowser);
for (const dialog of document.querySelectorAll("dialog")) {
  new MutationObserver(placeBrowser).observe(dialog, { attributeFilter: ["open"] });
}

function browse(url) {
  state.hasPage = true;
  show("browse");
  send("browse", { url });
}

function ask(title, text, yes, style, action) {
  $("c-title").textContent = title;
  $("c-text").textContent = text;
  $("c-yes").textContent = yes;
  $("c-yes").className = style;
  $("c-yes").onclick = () => { $("confirm").close(); action(); };
  $("confirm").showModal();
}

function toast(kind, text, action) {
  const box = document.createElement("div");
  box.className = `toast ${kind}`;
  const label = document.createElement("span");
  label.textContent = text;
  const button = document.createElement("button");
  button.textContent = action ? action.label : "Close";
  button.onclick = () => { box.remove(); action?.run(); };
  box.append(label, button);
  $("toasts").append(box);
  if (kind !== "error" && !action) setTimeout(() => box.remove(), 6000);
}

const handlers = {
  init(m) {
    state.photoHost = m.photoHost;
    $("version").textContent = m.version;
  },
  library(m) {
    state.properties = m.properties.map((p) => ({
      ...p,
      num: Object.fromEntries(["price", "sqft", "beds", "baths"].map((k) => [k, toNumber(p.details?.[k])])),
    }));
    $("root").textContent = m.root;
    if (m.select) state.selected = m.select;
    if (!current()) state.selected = null;
    drawList();
    drawProperty();
  },
  status(m) {
    const working = m.state === "busy" || m.state === "attention";
    $("status").textContent = m.text;
    $("status").dataset.state = m.state;
    $("start").disabled = working;
    $("stop").disabled = !working;
    if (working && !m.total) $("progress").removeAttribute("value");
    else $("progress").value = m.total ? m.done / m.total : 0;
    if (m.state === "done") $("url").value = "";
  },
  browser(m) {
    if (document.activeElement !== $("address")) $("address").value = m.url === "about:blank" ? "" : m.url;
    $("back").disabled = !m.canGoBack;
    $("forward").disabled = !m.canGoForward;
    $("download-current").disabled = !m.isListing;
    $("download-current").title = m.isListing ? "" : "Open a home's page first";
  },
  showBrowser() { state.hasPage = true; show("browse"); },
  showProperty(m) { show("library"); select(m.name); },
  toast(m) { toast(m.kind, m.text); },
  update(m) { toast("ok", `Version ${m.version} is available.`, { label: "Get it", run: () => send("openReleases") }); },
};
host.addEventListener("message", (e) => handlers[e.data.type]?.(e.data));

// ---- Wiring ---------------------------------------------------------------------------------------

const click = (id, run) => { $(id).onclick = run; };
click("github", () => send("openGitHub"));
click("stop", () => send("stop"));
click("refresh", () => send("refresh"));
click("export", () => send("exportCsv"));
click("updates", () => send("checkUpdates"));
click("change-library", () => send("changeLibrary"));
click("open-converter", () => $("converter").showModal());
click("tab-library", () => show("library"));
click("tab-browse", () => show("browse"));
click("go-browse", () => show("browse"));
click("open-listing", () => browse(current().details.url));
click("open-folder", () => send("openFolder", { name: state.selected }));
click("delete", confirmDelete);
click("back", () => send("back"));
click("forward", () => send("forward"));
click("reload", () => send("reload"));
click("download-current", () => send("downloadCurrent"));
click("c-no", () => $("confirm").close());
click("k-no", () => $("converter").close());
click("k-yes", () => {
  $("converter").close();
  send("convert", {
    format: document.querySelector("[name=format]:checked").value,
    deleteOriginals: $("delete-originals").checked,
  });
});
click("v-close", () => $("viewer").close());
click("v-img", () => $("viewer").close());
click("v-prev", () => showPhoto(state.photoIndex - 1));
click("v-next", () => showPhoto(state.photoIndex + 1));
click("clear", () => {
  for (const el of $("filters").querySelectorAll("input, select")) el.value = "";
  drawList();
});
for (const button of document.querySelectorAll("[data-site]")) button.onclick = () => browse(button.dataset.site);

$("download-form").onsubmit = (e) => {
  e.preventDefault();
  send("download", { url: $("url").value });
};
$("address-bar").onsubmit = (e) => {
  e.preventDefault();
  $("address").blur();
  browse($("address").value);
};
$("filters").oninput = drawList;
$("zoom").oninput = (e) => document.documentElement.style.setProperty("--thumb", `${e.target.value}px`);

$("rows").onclick = (e) => {
  const row = e.target.closest("tr");
  if (row) { show("library"); select(row.dataset.name); }
};
$("rows").onkeydown = (e) => {
  const row = e.target.closest("tr");
  const next = { ArrowDown: row.nextElementSibling, ArrowUp: row.previousElementSibling }[e.key];
  if (next) { e.preventDefault(); next.focus(); show("library"); select(next.dataset.name); }
  else if (e.key === "Enter") { show("library"); select(row.dataset.name); }
  else if (e.key === "Delete") { select(row.dataset.name); confirmDelete(); }
};
for (const th of document.querySelectorAll("th")) {
  th.firstElementChild.onclick = () => {
    const key = th.dataset.sort;
    state.sort = { key, dir: state.sort.key === key ? -state.sort.dir : 1 };
    drawList();
  };
}
document.addEventListener("keydown", (e) => {
  if (!$("viewer").open) return;
  if (e.key === "ArrowLeft") showPhoto(state.photoIndex - 1);
  if (e.key === "ArrowRight") showPhoto(state.photoIndex + 1);
});
$("splitter").onpointerdown = (e) => {
  $("splitter").setPointerCapture(e.pointerId);
  $("splitter").onpointermove = (move) => {
    $("side").style.width = `${Math.min(Math.max(move.clientX, 380), window.innerWidth - 560)}px`;
  };
  $("splitter").onpointerup = () => { $("splitter").onpointermove = null; };
};

send("ready");
