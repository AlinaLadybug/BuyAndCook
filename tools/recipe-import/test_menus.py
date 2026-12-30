"""Run: python -m unittest discover tools/recipe-import"""
import io
import json
import tempfile
import unittest
from contextlib import redirect_stdout
from pathlib import Path
from unittest import mock

import crawl
from menus import menu_errors

SAMPLE = Path(__file__).parents[2] / "src/BuyAndCook.Mobile/wwwroot/data/recipes.json"


def menu(*dishes, **changes):
    return {"id": "m", "title": "Тиждень", "author": "BuyAndCook", "topics": ["Дім"],
            "dishes": [{"day": d, "meal": m, "recipeId": r} for d, m, r in dishes], **changes}


class MenuTests(unittest.TestCase):
    def test_sample_menus_are_valid(self):
        data = json.loads(SAMPLE.read_text(encoding="utf-8-sig"))
        self.assertEqual(len(data["menus"]), 2)
        self.assertEqual(menu_errors(data["menus"], {r["id"] for r in data["recipes"]}), [])

    def test_bad_menus(self):
        good = (1, "lunch", "a")
        cases = {
            "menus is not an array": {},
            "menu 1: not an object": [1],
            "menu 1: no id": [menu(good, id="")],
            "menu m: duplicate id": [menu(good), menu(good)],
            "menu m: no title": [menu(good, title=None)],
            "menu m: author is not a string": [menu(good, author=1)],
            "menu m: topics is not an array of strings": [menu(good, topics="Дім")],
            "menu m: dishes is not an array": [menu(dishes=None)],
            "menu m, dish 1: not an object": [menu(dishes=[1])],
            "menu m, dish 1: day is not an integer 1..7": [menu((8, "lunch", "a"))],
            "menu m, dish 1: unknown meal": [menu((1, "supper", "a"))],
            "menu m, dish 1: unknown recipe": [menu((1, "lunch", "x"))],
            "menu m, dish 2: the recipe is already in the menu": [menu(good, (2, "dinner", "a"))],
        }
        for expected, menus in cases.items():
            with self.subTest(expected=expected):
                self.assertEqual(menu_errors(menus, {"a"}), [expected])

    def test_crawl_keeps_menus(self):
        with tempfile.TemporaryDirectory() as folder, mock.patch.object(crawl, "Fetcher"), \
                mock.patch.object(crawl, "listing_ids", return_value=[]), redirect_stdout(io.StringIO()):
            out = Path(folder, "recipes.json")
            out.write_text(json.dumps({"recipes": [], "menus": [menu()]}), encoding="utf-8")
            with mock.patch.object(crawl, "OUT", out):
                crawl.main()
            self.assertEqual(json.loads(out.read_text(encoding="utf-8"))["menus"], [menu()])


if __name__ == "__main__":
    unittest.main()
