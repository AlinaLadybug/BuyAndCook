"""Run: python -m unittest discover tools/recipe-import"""
import json
import unittest

from parse import clean_title, parse_line, recipe_from_html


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


if __name__ == "__main__":
    unittest.main()
