// Runs inside the open Redfin or Zillow page, in a separate script world the page cannot see.
// Returns the listing's details and photo addresses, or null while the page is still loading.
if (document.readyState === "loading") return null;

const MISSING = "N/A";
const clean = (text) => (text ?? "").replace(/\s+/g, " ").trim() || null;
const number = (text) => /\d[\d,]*(?:\.\d+)?/.exec(text ?? "")?.[0] ?? MISSING;
// Page data often writes "/" as \u002F or \/ inside scripts.
const unescape = (text) => text.replace(/\\u002F/gi, "/").replaceAll("\\/", "/");
const first = (...selectors) => {
  for (const s of selectors) {
    const text = clean(document.querySelector(s)?.textContent);
    if (text) return text;
  }
  return null;
};

function address() {
  const title = document.title;
  const text = (title.includes("|") ? clean(title.split("|")[0]) : null) ?? first("h1.full-address", "h1") ?? "";
  // The same clean-up as the Windows app, so both name a home's folder alike.
  return text.replace(/[<>:"/\\|?*,\x00-\x1f]/g, "").replace(/\s+/g, " ").trim()
    .slice(0, 120).replace(/^[. ]+|[. ]+$/g, "");
}

// ---- Redfin ----

function redfin() {
  let beds, baths, sqft;
  for (const block of document.querySelectorAll(".stat-block")) {
    const value = clean(block.querySelector(".statsValue")?.textContent);
    const label = clean(block.querySelector(".statsLabel")?.textContent)?.toLowerCase();
    if (!value || !label) continue;
    if (label.includes("bed")) beds ??= value;
    else if (label.includes("bath")) baths ??= value;
    else if (label.includes("sq")) sqft ??= value;
  }
  return {
    price: first("[data-rf-test-id='abp-price'] .statsValue", "div.statsValue", "[data-rf-test-id='av-price']", "[data-rf-test-id='abp-price']"),
    beds: beds ?? first("[data-rf-test-id='abp-beds']", "[data-rf-test-id='av-beds']"),
    baths: baths ?? first("[data-rf-test-id='abp-baths']", "[data-rf-test-id='av-baths']"),
    sqft: sqft ?? first("[data-rf-test-id='abp-sqFt']", "[data-rf-test-id='av-sqFt']"),
    description: first("#marketing-remarks-scroll", "div.remarks", "#marketing-remarks", "p.property-description"),
    photos: redfinPhotos(unescape(document.documentElement.outerHTML)),
  };
}

function redfinPhotos(html) {
  const groups = new Map();
  const seen = new Set();
  for (const [, cdn, folder, name] of html.matchAll(/ssl\.cdn-redfin\.com\/photo\/(\d+)\/(?:bigphoto|mbphoto|mbphotov3)\/(\d+)\/([A-Za-z0-9-]+_\w+)\./g)) {
    if (seen.has(`${folder}/${name}`)) continue;
    seen.add(`${folder}/${name}`);
    const stem = `https://ssl.cdn-redfin.com/photo/${cdn}/bigphoto/${folder}/${name}`;
    const listing = name.split("_")[0];
    if (!groups.has(listing)) groups.set(listing, []);
    groups.get(listing).push({ name, urls: [`${stem}.webp`, `${stem}.jpg`] });
  }
  // Names start with the listing number. Strays with another number belong to nearby homes on the page.
  return [...groups.values()].reduce((best, g) => (g.length > best.length ? g : best), []);
}

// ---- Zillow ----

function zillowProperty() {
  try {
    let node = JSON.parse(document.querySelector("#__NEXT_DATA__").textContent).props.pageProps.componentProps.gdpClientCache;
    if (typeof node === "string") node = JSON.parse(node); // Zillow usually stores this part as JSON inside a string.
    return Object.values(node).find((entry) => entry?.property && typeof entry.property === "object")?.property ?? {};
  } catch {
    return {};
  }
}

function zillow() {
  const p = zillowProperty();
  const positive = (key) => (typeof p[key] === "number" && p[key] > 0 ? p[key] : null);
  const grouped = (key) => positive(key)?.toLocaleString("en-US", { maximumFractionDigits: 0 });

  let beds = positive("bedrooms")?.toString();
  let baths = positive("bathrooms")?.toString();
  let sqft = grouped("livingArea");
  for (const box of document.querySelectorAll("[data-testid='bed-bath-sqft-fact-container']")) {
    const text = clean(box.textContent)?.toLowerCase() ?? "";
    if (/bed|bd/.test(text)) beds ??= text;
    else if (/ba/.test(text)) baths ??= text;
    else if (/sq/.test(text)) sqft ??= text;
  }

  // The listing's own photo list leaves out the "similar homes" pictures on the same page.
  let photos = [];
  for (const key of ["responsivePhotos", "originalPhotos", "photos"]) {
    if (!photos.length && Array.isArray(p[key])) photos = zillowPhotos(JSON.stringify(p[key]));
  }
  if (!photos.length) photos = zillowPhotos(unescape(document.documentElement.outerHTML));

  return {
    price: grouped("price") ? `$${grouped("price")}` : first("[data-testid='price']"),
    beds, baths, sqft, photos,
    description: clean(typeof p.description === "string" ? p.description : "") ?? first("[data-testid='description']"),
  };
}

function zillowPhotos(text) {
  const found = text.matchAll(/photos\.zillowstatic\.com\/fp\/([a-f0-9]{16,})-(?:cc_ft_\d+|uncropped_scaled_within_\d+_\d+|p_[a-z])/g);
  return [...new Set([...found].map((m) => m[1]))].map((id) => ({
    name: id,
    urls: ["cc_ft_1536", "cc_ft_1344", "cc_ft_960", "uncropped_scaled_within_1536_1152"]
      .flatMap((size) => [`webp`, `jpg`].map((ext) => `https://photos.zillowstatic.com/fp/${id}-${size}.${ext}`)),
  }));
}

const found = /(^|\.)zillow\.com$/i.test(location.hostname) ? zillow() : redfin();
return {
  address: address(),
  url: location.origin + location.pathname,
  price: found.price ?? MISSING,
  beds: number(found.beds), baths: number(found.baths), sqft: number(found.sqft),
  description: found.description ?? "No description available",
  photos: found.photos,
};
