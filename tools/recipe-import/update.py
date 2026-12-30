"""Add author, servings and totalMinutes to an existing dataset: python update.py IN OUT"""
import json
import sys
from pathlib import Path

from fetch import Blocked, Fetcher, Gone
from parse import details, recipe_from_html
from save import replace_text

ADDED = ("author", "servings", "totalMinutes")


def dump(data):
    return json.dumps(data, ensure_ascii=False, indent=2)


def rest(data):
    """Everything this command must leave alone, key order included."""
    return dump({**data, "recipes": [{k: v for k, v in r.items() if k not in ADDED} for r in data["recipes"]]})


def main(source, target):
    if Path(source).resolve() == Path(target).resolve():
        raise SystemExit("OUT must differ from IN")
    data = json.loads(Path(source).read_text(encoding="utf-8"))
    before = rest(data)
    gone, unreadable, changed = [], [], []
    with Fetcher() as fetcher:
        for recipe in data["recipes"]:
            url = recipe["sourceUrl"]
            try:
                page = fetcher.get(url)
            except Gone as e:
                gone.append(str(e))
                continue
            rid = recipe["id"].removeprefix("cookpad-")
            fields, bad = details(page, rid, url)
            # Servings of an edited recipe do not fit the amounts stored before.
            if "servings" in fields and recipe_from_html(page, rid, url)[0]["ingredients"] != recipe["ingredients"]:
                del fields["servings"]
                changed.append(recipe["id"])
            recipe.update(fields)
            unreadable += [f"{recipe['id']} {value}" for value in bad]
    assert rest(data) == before, "existing data changed"
    replace_text(Path(target), dump(data))
    print(f"Gone pages, old data kept: {len(gone)}", *gone, sep="\n  ")
    print(f"Unreadable values: {len(unreadable)}", *unreadable, sep="\n  ")
    print(f"Ingredients changed, servings not added: {len(changed)}", *changed, sep="\n  ")
    for field in ADDED:
        print(f"with {field}: {sum(field in r for r in data['recipes'])}")
    print(f"Wrote {len(data['recipes'])} recipes to {target}")


if __name__ == "__main__":
    try:
        main(*sys.argv[1:])
    except Blocked as e:
        raise SystemExit(f"STOPPED, the site blocked or challenged the request: {e}")
