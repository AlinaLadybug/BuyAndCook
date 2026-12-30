"""Run: python -m unittest discover tools/recipe-import"""
import io
import json
import tempfile
import unittest
from contextlib import redirect_stdout
from pathlib import Path
from unittest import mock

import update
from parse import clean_title, parse_line, recipe_from_html, servings, total_minutes


def short(line):
    return [(i["name"], i["quantity"], i["unit"]) for i in parse_line(line)]


class ParseLineTests(unittest.TestCase):
    def test_lines(self):
        cases = {
            "1 л молока": [("Молоко", 1, "л")],
            "200г борошна": [("Борошно", 200, "г")],
            "½ ч. л. солі": [("Сіль", 0.5, "ч. л.")],
            "1,5 ч.л. цукру": [("Цукор", 1.5, "ч. л.")],
            "2-3 ст. л. олії": [("Олія", 3, "ст. л.")],
            "950 г -1 кг борошна": [("Борошно", 1, "кг")],
            "2 склянки води": [("Вода", 500, "мл")],
            "1 склянка цукру": [("Цукор", 200, "г")],
            "1/2 горнятка рису (100г)": [("Рис", 100, "г")],
            "100 г + 50 г вершкового масла": [("Вершкове масло", 150, "г")],
            "3 зубчики часнику": [("Часник", 3, "зубчик")],
            "2 🧅 цибулини": [("Цибуля", 2, "шт")],
            "Дрібка солі": [("Сіль", 1, "щіпка")],
            "Сіль, перець за смаком": [("Сіль", 0, "за смаком"), ("Чорний перець", 0, "за смаком")],
            "Сіль та перець": [("Сіль", 0, "за смаком"), ("Чорний перець", 0, "за смаком")],
            "1 шт. перець солодкий": [("Солодкий перець", 1, "шт")],
            "3 горнятка води (1 л)": [("Вода", 1, "л")],
            "2 великих буряки (молодих)": [("Буряк", 2, "шт")],
        }
        for line, expected in cases.items():
            with self.subTest(line=line):
                self.assertEqual(short(line), expected)

    def test_headers_and_equipment_are_not_ingredients(self):
        for line in (" Складники", "Інгредієнти:", "Начинка:", "Пергамент", "🌿 Для тіста:"):
            with self.subTest(line=line):
                self.assertEqual(parse_line(line), [])

    def test_titles(self):
        self.assertEqual(clean_title("Справжній ЯБЛУЧНИЙ КИСІЛЬ: рецепт! 🥛/Українська Кухня"), "Яблучний кисіль")
        self.assertEqual(clean_title("Юшка з грибами. Українська кухня"), "Юшка з грибами")
        self.assertEqual(clean_title("Галушки 🥟"), "Галушки")

    def test_author(self):
        def recipe(**extra):
            data = {"@type": "Recipe", "name": "Борщ", **extra}
            page = f'<script type="application/ld+json">{json.dumps(data)}</script>'
            return recipe_from_html(page, "1", "https://cookpad.com/ua/recipes/1")[0]

        for author in ("  Інна ", {"@type": "Person", "name": "Інна"},
                       [{"@type": "Organization", "name": " Інна"}, "Олег"], [{"@id": "#a"}, "Інна"]):
            with self.subTest(author=author):
                self.assertEqual(recipe(author=author)["author"], "Інна")
        for extra in ({}, {"author": None}, {"author": "  "}, {"author": []}, {"author": {"@id": "#a"}}):
            with self.subTest(extra=extra):
                self.assertNotIn("author", recipe(**extra))

    def test_servings(self):
        cases = {"8 порцій": 8, "1 порція": 1, "3 порції": 3, "4 особи": 4, "на 6 осіб": 6, "5-7 порцій": 7,
                 "1 торт": None, "20 шт": None, "2 кг": None, "4": None, "2 по 5 шт.": None,
                 "0 порцій": None, "101 порція": None, "": None,
                 "на 1 порцію": 1, "4 людини": 4, "5 людей": 5, "1 людина": 1}
        for text, expected in cases.items():
            with self.subTest(text=text):
                self.assertEqual(servings(text), expected)

    def test_total_minutes(self):
        cases = {"50 хвилин": 50, "15 хв.": 15, "1 година": 60, "3 години": 180, "2 год 10 хв": 130,
                 "20–35 хвилин": 35, "Час приготування: 25-40 хвилин": 40,
                 "1–2 години": 120, "1,5 години": 90, "1.5 год": 90,
                 "3 години на тісто і ще випікати": None, "швидко": None, "90": None, "": None}
        for text, expected in cases.items():
            with self.subTest(text=text):
                self.assertEqual(total_minutes(text), expected)

    def test_optional_fields(self):
        def recipe(time="", **extra):
            data = {"@type": "Recipe", "name": "Борщ", **extra}
            page = f'<script type="application/ld+json">{json.dumps(data)}</script>{time}'
            return recipe_from_html(page, "1", "https://cookpad.com/ua/recipes/1")

        found, unreadable = recipe('<div id="cooking_time_recipe_1"><span>45 хв</span></div>', recipeYield="4 порції")
        self.assertEqual((found["servings"], found["totalMinutes"], unreadable), (4, 45, []))
        found, unreadable = recipe('<div id="cooking_time_recipe_2">45 хв</div>', recipeYield="1 торт")
        self.assertNotIn("servings", found)
        self.assertNotIn("totalMinutes", found)
        self.assertEqual(unreadable, ["servings: '1 торт'"])

    def test_update_adds_servings_only_to_unchanged_ingredients(self):
        def recipe(rid):
            return {"id": f"cookpad-{rid}", "name": "Борщ", "imageUrl": None, "sourceUrl": f"https://cookpad.com/ua/recipes/{rid}",
                    "ingredients": [{"name": "Вода", "quantity": 2, "unit": "л"}], "steps": ["Зварити."]}

        class Pages:
            def __enter__(self):
                return self

            def __exit__(self, *error):
                pass

            def get(self, url):
                water = "2 л води" if url.endswith("/1") else "3 л води"
                data = {"@type": "Recipe", "name": "Борщ", "author": "Оля", "recipeYield": "4 порції",
                        "recipeIngredient": [water]}
                return f'<script type="application/ld+json">{json.dumps(data)}</script>'

        with tempfile.TemporaryDirectory() as folder, mock.patch.object(update, "Fetcher", Pages), \
                redirect_stdout(io.StringIO()) as report:
            source, target = Path(folder, "in.json"), Path(folder, "out.json")
            source.write_text(json.dumps({"recipes": [recipe("1"), recipe("2")]}), encoding="utf-8")
            update.main(source, target)
            same, edited = json.loads(target.read_text(encoding="utf-8"))["recipes"]

        self.assertEqual(same["servings"], 4)
        self.assertNotIn("servings", edited)
        self.assertEqual(edited["author"], "Оля")
        self.assertIn("Ingredients changed, servings not added: 1\n  cookpad-2\n", report.getvalue())


if __name__ == "__main__":
    unittest.main()
