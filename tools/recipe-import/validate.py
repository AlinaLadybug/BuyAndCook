"""Check artifacts/recipes.json against docs/CONTRACT.md."""
import json
import sys
import unicodedata

from menus import menu_errors
from parse import HEADER, UNITS_ALLOWED

data = json.load(open(sys.argv[1], encoding="utf-8"))
recipes = data["recipes"]
errors = menu_errors(data.get("menus", []), {r["id"] for r in recipes})
if len(recipes) != 100:
    errors.append(f"expected 100 recipes, got {len(recipes)}")
if len({r["id"] for r in recipes}) != len(recipes):
    errors.append("duplicate ids")
for r in recipes:
    where = r.get("id")
    if set(r) - {"author", "servings", "totalMinutes"} != {"id", "name", "imageUrl", "sourceUrl", "ingredients", "steps"}:
        errors.append(f"{where}: wrong fields")
    if not isinstance(r.get("author"), (str, type(None))):
        errors.append(f"{where}: author is not a string")
    for field, top in (("servings", 100), ("totalMinutes", 10080)):
        if field in r and not (type(r[field]) is int and 1 <= r[field] <= top):
            errors.append(f"{where}: {field} is not an integer 1..{top}")
    if not r["name"] or "/" in r["name"] or not r["ingredients"] or not r["steps"]:
        errors.append(f"{where}: bad name, or no ingredients or steps")
    if any(unicodedata.category(c) == "So" for c in r["name"]):
        errors.append(f"{where}: emoji in recipe name")
    for i in r["ingredients"]:
        name, quantity, unit = i["name"], i["quantity"], i["unit"]
        if not name or not name[0].isalpha() or not name[0].isupper() or HEADER.search(name):
            errors.append(f"{where}: bad ingredient name {name!r}")
        if not isinstance(quantity, (int, float)) or quantity < 0:
            errors.append(f"{where}: bad quantity {quantity!r}")
        if unit not in UNITS_ALLOWED or (quantity == 0) != (unit == "за смаком"):
            errors.append(f"{where}: bad unit {unit!r} for {name} {quantity}")

items = [i for r in recipes for i in r["ingredients"]]
known = sum(1 for i in items if i["quantity"])
print("\n".join(errors[:30]))
print(f"recipes: {len(recipes)}, ingredients: {len(items)}, with quantity: {known} ({known / len(items):.1%})")
print("FAIL" if errors else "OK")
sys.exit(bool(errors))
