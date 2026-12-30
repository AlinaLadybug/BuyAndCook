"""Checks of the optional `menus` array of recipes.json, see docs/CONTRACT.md."""
import re

MEALS = ("breakfast", "lunch", "dinner")
MENU_ID = re.compile(r"[a-z0-9]+(-[a-z0-9]+)*")


def text(value):
    return isinstance(value, str) and value.strip() != ""


def menu_errors(menus, recipe_ids):
    if not isinstance(menus, list):
        return ["menus is not an array"]
    errors, seen = [], set()
    for number, menu in enumerate(menus, 1):
        if not isinstance(menu, dict):
            errors.append(f"menu {number}: not an object")
            continue
        menu_id = menu.get("id")
        where = f"menu {menu_id if text(menu_id) else number}"
        if not text(menu_id):
            errors.append(f"{where}: no id")
        elif len(menu_id) > 60 or not MENU_ID.fullmatch(menu_id):
            errors.append(f"{where}: bad id")
        elif menu_id in seen:
            errors.append(f"{where}: duplicate id")
        else:
            seen.add(menu_id)
        if not text(menu.get("title")):
            errors.append(f"{where}: no title")
        if not isinstance(menu.get("author", ""), str):
            errors.append(f"{where}: author is not a string")
        topics = menu.get("topics", [])
        if not isinstance(topics, list) or not all(text(t) for t in topics):
            errors.append(f"{where}: topics is not an array of strings")
        dishes = menu.get("dishes")
        if not isinstance(dishes, list):
            errors.append(f"{where}: dishes is not an array")
            continue
        used = set()
        for position, dish in enumerate(dishes, 1):
            at = f"{where}, dish {position}"
            if not isinstance(dish, dict):
                errors.append(f"{at}: not an object")
                continue
            if not (type(dish.get("day")) is int and 1 <= dish["day"] <= 7):
                errors.append(f"{at}: day is not an integer 1..7")
            if dish.get("meal") not in MEALS:
                errors.append(f"{at}: unknown meal")
            recipe_id = dish.get("recipeId")
            if not isinstance(recipe_id, str) or recipe_id not in recipe_ids:
                errors.append(f"{at}: unknown recipe")
            elif recipe_id in used:
                errors.append(f"{at}: the recipe is already in the menu")
            else:
                used.add(recipe_id)
    return errors
