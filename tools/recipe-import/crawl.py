"""Collect Ukrainian-cuisine recipes from cookpad.com/ua and write artifacts/recipes.json.

Order: the default order of the site's own search for "українська кухня" (newest first;
sorting by popularity is a Cookpad Premium feature).
"""
import json
import re
from collections import Counter
from urllib.parse import quote

from scrapling.parser import Selector

from fetch import ROOT, Blocked, Fetcher
from parse import recipe_from_html
from save import replace_text

BASE = "https://cookpad.com/ua"
LISTING = f"{BASE}/rl/{quote('українська кухня')}"
COUNT = 100
OUT = ROOT / "artifacts" / "recipes.json"
# Tagged "Ukrainian cuisine" by their authors but not Ukrainian dishes.
EXCLUDED = {"26855205", "26741484"}


def listing_ids(html):
    hrefs = Selector(html).css("a::attr(href)").getall()
    return list(dict.fromkeys(m[1] for h in hrefs if (m := re.match(r"/ua/recipes/(\d+)", h))))


def main():
    recipes, seen, unparsed = [], set(), Counter()
    with Fetcher() as fetcher:
        page = 0
        while len(recipes) < COUNT:
            page += 1
            ids = listing_ids(fetcher.get(LISTING if page == 1 else f"{LISTING}?page={page}"))
            new = [i for i in ids if i not in seen and i not in EXCLUDED]
            if not new:
                break
            for rid in new:
                seen.add(rid)
                url = f"{BASE}/recipes/{rid}"
                recipe, skipped = recipe_from_html(fetcher.get(url), rid, url)
                unparsed.update(skipped)
                if re.search("[ыэъё]", json.dumps({**recipe, "author": None}, ensure_ascii=False)):
                    print(f"skipped {url}: Russian-language recipe")
                elif recipe["ingredients"] and recipe["steps"]:
                    recipes.append(recipe)
                    print(f"[{len(recipes)}/{COUNT}] {rid}", flush=True)
                else:
                    print(f"skipped {url}: no ingredients or no steps")
                if len(recipes) == COUNT:
                    break

    # Menus are curated by hand: carry them over. Read now, so that edits made during the crawl survive.
    old = json.loads(OUT.read_text(encoding="utf-8")) if OUT.exists() else {}
    kept = {"menus": old["menus"]} if "menus" in old else {}
    replace_text(OUT, json.dumps({"recipes": recipes, **kept}, ensure_ascii=False, indent=2))
    print(f"\nUnparsed lines and values: {sum(unparsed.values())}")
    for line, n in unparsed.items():
        print(f"  {n}x {line!r}")
    print(f"Wrote {len(recipes)} recipes to {OUT}")


if __name__ == "__main__":
    try:
        main()
    except Blocked as e:
        raise SystemExit(f"STOPPED, the site blocked or challenged the request: {e}")
