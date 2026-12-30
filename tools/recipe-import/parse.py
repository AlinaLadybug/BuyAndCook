"""Turn Cookpad ingredient lines and titles into the recipes.json contract shape."""
import html
import json
import re
import unicodedata

import pymorphy3
from scrapling.parser import Selector

MORPH = pymorphy3.MorphAnalyzer(lang="uk")
UNKNOWN = "за смаком"
# Units the contract names, then the passthrough ones this importer emits.
UNITS_ALLOWED = {"г", "кг", "мл", "л", "ч. л.", "ст. л.", "шт", "зубчик", "щіпка", UNKNOWN,
              "пучок", "пакетик", "головка", "мг"}

# Frequent ingredients: first matching pattern wins, so specific ones come first.
ALIASES = [(re.compile(p), name) for p, name in (
    (r"приправ\w* до картопл", "Приправа до картоплі"), (r"приправ\w* до сала", "Приправа до сала"),
    (r"\bолі[яїюі]", "Олія"),
    (r"вершк\w* масл|^масл", "Вершкове масло"), (r"сметан", "Сметана"), (r"йогурт", "Йогурт"),
    (r"кефір|кисле молоко", "Кефір"), (r"вершк|вершків", "Вершки"), (r"молок", "Молоко"),
    (r"сироватк", "Сироватка"), (r"бульйон", "Бульйон"), (r"узвар", "Узвар"), (r"\bвод[ауи]\b", "Вода"),
    (r"пудр", "Цукрова пудра"), (r"ваніл\w* цук", "Ванільний цукор"), (r"цук[ор]", "Цукор"),
    (r"суміш перц", "Суміш перців"), (r"горош\w*.*пер(ец|ц)|пер(ец|ц)\w*.*горош", "Чорний перець горошком"),
    (r"(солод|болгар)\w* пер(ец|ц)|пер(ец|ц)\w* (солод|болгар)", "Солодкий перець"),
    (r"червон\w*.*пер(ец|ц)", "Червоний перець"), (r"запашн\w* пер(ец|ц)", "Запашний перець"),
    (r"паприк", "Паприка"), (r"пер(ец|ц)", "Чорний перець"),
    (r"\b(сіль|солі)\b", "Сіль"),
    (r"гречан\w* борошн", "Гречане борошно"), (r"борошн", "Борошно"), (r"манк|манн", "Манна крупа"),
    (r"кукурудзян\w* круп", "Кукурудзяна крупа"), (r"крохмал", "Крохмаль"),
    (r"сухих або .*дріж|сух\w* дріж", "Сухі дріжджі"), (r"дріж", "Дріжджі"), (r"\bсод[аиу]\b", "Сода"),
    (r"розпушувач|порошк\w* до печив", "Розпушувач"),
    (r"зелен\w* цибул", "Зелена цибуля"), (r"син\w* цибул", "Синя цибуля"), (r"цибул", "Цибуля"),
    (r"стріл\w* часник", "Часникові стрілки"), (r"(сух|гранул)\w* часник", "Сушений часник"),
    (r"часник|чеснок", "Часник"), (r"моркв", "Морква"), (r"картоп", "Картопля"),
    (r"квашен\w* капуст", "Квашена капуста"), (r"капуст", "Капуста"), (r"буряк", "Буряк"),
    (r"кабачк", "Кабачки"), (r"гарбуз|кабака", "Гарбуз"), (r"баклажан", "Баклажани"),
    (r"томатн\w* паст", "Томатна паста"), (r"томатн\w* со[ку]|томатн\w* сік", "Томатний сік"),
    (r"сушен\w* томат", "Сушені томати"), (r"помідор|парадич", "Помідори"),
    (r"жовтк", "Жовтки"), (r"яйц|яєць", "Яйця"),
    (r"плавлен\w* сир", "Плавлений сир"), (r"пармезан", "Пармезан"), (r"бринз", "Бринза"),
    (r"\bсир(у|ок)?\b", "Сир кисломолочний"), (r"смальц", "Смалець"), (r"\bсал[оа]\b", "Сало"),
    (r"грудинк", "Копчена грудинка"), (r"\bмед(у)?\b", "Мед"), (r"\bмак(у)?\b", "Мак"),
    (r"пшон", "Пшоно"), (r"греч", "Гречка"), (r"\bрис[у]?\b|\bриж", "Рис"), (r"квасол", "Квасоля"),
    (r"пшениц", "Пшениця"), (r"повидл", "Яблучне повидло"), (r"сушен\w* груш", "Сушені груші"),
    (r"сушен\w* яблу?к", "Сушені яблука"), (r"яблу?к", "Яблука"), (r"вишн|вишен", "Вишні"),
    (r"калин", "Калина"), (r"журавлин", "Журавлина"), (r"шовковиц", "Шовковиця"),
    (r"лимонн\w* со[ку]|лимонн\w* сік", "Лимонний сік"), (r"лимонн\w* кислот", "Лимонна кислота"),
    (r"цедр", "Цедра лимона"), (r"лавр", "Лавровий лист"), (r"петруш", "Петрушка"),
    (r"кріп|кропу", "Кріп"), (r"щавл|щавел", "Щавель"), (r"зелен[ьі]", "Зелень"), (r"хрон|хрін", "Хрін"),
    (r"печериц", "Печериці"), (r"гриб", "Гриби"), (r"язик", "Яловичий язик"),
    (r"курин\w* печін|куряч\w* печін", "Куряча печінка"), (r"свин\w* печін", "Свиняча печінка"),
    (r"печінк", "Печінка"), (r"сердеч", "Курячі серця"), (r"оселед", "Філе оселедця"),
    (r"карас", "Карасі"), (r"кістк", "Свинячі кістки"), (r"ребер|ребра", "Свинячі ребра"),
    (r"куряч\w* філе", "Куряче філе"), (r"стегн", "Курячі стегна"), (r"крил", "Курячі крила"),
    (r"окост", "Курячі окости"), (r"півень", "Півень"), (r"куряч\w* фарш", "Курячий фарш"),
    (r"фарш", "Фарш"), (r"свин", "Свинина"), (r"м['’]яс", "М'ясо"), (r"спец", "Спеції"),
    (r"оцет|оцту", "Оцет"), (r"горілк", "Горілка"), (r"коріандр", "Коріандр"), (r"імбир", "Імбир"),
    (r"кориц", "Кориця"), (r"какао", "Какао"), (r"желатин", "Желатин"), (r"сухар", "Панірувальні сухарі"),
    (r"лаваш", "Лаваш"), (r"хліб", "Хліб"), (r"печив", "Печиво"), (r"локшин|лапш", "Локшина"),
    (r"шинк", "Шинка"), (r"рівень|рів[еі]нь|ревен|ревін", "Ревінь"),
    (r"маринован\w* огірк", "Мариновані огірки"), (r"солон\w* огірк", "Солоні огірки"),
    (r"огірк", "Огірки")
)]

LIQUIDS = {"Вода", "Молоко", "Кефір", "Олія", "Сметана", "Вершки", "Сироватка", "Бульйон", "Узвар",
           "Томатний сік", "Помідори", "Йогурт"}
CUP_GRAMS = {"Цукор": 200, "Борошно": 160, "Гречане борошно": 160, "Рис": 200, "Пшоно": 200,
             "Гречка": 200, "Журавлина": 150, "Гарбуз": 150}

UNITS = [(re.compile(rf"(?:{p})(?![\w'’])\.?\s*", re.I), unit) for p, unit in (
    (r"кг", "кг"), (r"мг", "мг"), (r"грамів|грами|грама|грам|гр|г", "г"),
    (r"мілілітрів|мілілітра|мл", "мл"), (r"літрів|літри|літр|л", "л"),
    (r"ч\.?\s*л|ч\.\s*ложк\w*|чайн\w+ ложк\w+", "ч. л."),
    (r"ст\.?\s*л|ст\.\s*ложк\w*|столов\w+ ложк\w+|ложк\w+", "ст. л."),
    (r"склянк\w+|склянок|скл|горнят\w+|ст", "склянка"),
    (r"шт", "шт"), (r"зубчик\w*|зубки|зуб", "зубчик"),
    (r"щіпк\w+|дрібк\w+|пучка", "щіпка"), (r"пучок|пучки|пучків", "пучок"),
    (r"п\b", "пакетик"), (r"головк\w+", "головка"),
)]

NUMBER = r"(?:\d+/\d+|\d+(?:\.\d+)?|½|¼|¾)"
HEADER = re.compile(r"^(складники|інгредієнти|начинка|тісто|для [\w ]+)\s*:?$|:$", re.I)
EQUIPMENT = re.compile(r"пергамент|фольг|\bформ[аи]\b|пароварк", re.I)


def clean(text):
    text = html.unescape(text)
    text = "".join(c for c in text if unicodedata.category(c) not in ("So", "Sk", "Mn", "Cf")
                   or c in "\u0301\u0306\u0308")
    text = unicodedata.normalize("NFC", text).replace("♥", " ").replace("⚪", " ")
    return re.sub(r"\s+", " ", text).strip()


def number(text):
    if text in "½¼¾":
        return {"½": 0.5, "¼": 0.25, "¾": 0.75}[text]
    if "/" in text:
        top, bottom = text.split("/")
        return int(top) / int(bottom)
    return float(text)


def take_unit(text):
    for pattern, unit in UNITS:
        if m := pattern.match(text):
            return unit, text[m.end():]
    return None, text


def take_amount(text):
    """Split a leading amount off: (quantity, unit, rest). A range takes the upper bound."""
    if m := re.match(r"(половина|пів)\s+", text, re.I):
        unit, rest = take_unit(text[m.end():])
        return 0.5, unit or "шт", rest
    m = re.match(NUMBER, text)
    if not m:
        unit, rest = take_unit(text)
        return (1, unit, rest) if unit == "щіпка" else (0, None, text)
    quantity, rest = number(m[0]), text[m.end():].lstrip()
    unit, rest = take_unit(rest)
    if m := re.match(rf"[-–—]\s*({NUMBER})\s*", rest):
        quantity, rest = number(m[1]), rest[m.end():]
        upper, rest = take_unit(rest)
        unit = upper or unit
    if m := re.match(r"велик\w+\s+(?=головк)", rest):
        rest = rest[m.end():]
    if unit in (None, "шт"):  # "2 зубчики", "1-2 шт. зубчика"
        inner, after = take_unit(rest)
        if inner in ("зубчик", "пучок", "головка"):
            return quantity, inner, after
    return quantity, unit or "шт", rest


def nominative(text):
    """Fallback for names outside ALIASES: put a genitive head phrase in the nominative."""
    words = text.split()
    for i, word in enumerate(words):
        parses = MORPH.parse(word)
        if any("nomn" in p.tag for p in parses):
            if parses[0].tag.POS == "NOUN":
                break
            continue
        genitive = next((p for p in parses if "gent" in p.tag), None)
        if genitive is None:
            break
        form = genitive.inflect({"nomn", "plur"} if "plur" in genitive.tag else {"nomn"})
        words[i] = form.word if form else word
        if genitive.tag.POS == "NOUN":
            break
    return " ".join(words)


def canonical(text):
    """Nominative, capitalised ingredient name without preparation notes."""
    text = re.sub(r"\([^)]*\)?", " ", text).strip(" .,;:—–-*")
    first = re.split(r"\s+або\s+", text)[0]
    for candidate in (first, text):
        lowered = candidate.lower()
        for pattern, name in ALIASES:
            if pattern.search(lowered):
                return name
    first = re.split(r"\s+(?:для|за смаком|за бажанням|до смаку|[-—–])(?:\s|$)", first)[0]
    name = nominative(first.strip(" .,;:—–-").lower())
    return name[:1].upper() + name[1:]


def convert(quantity, unit, name, note):
    if unit != "склянка":
        return quantity, unit
    if m := re.search(rf"\(\s*({NUMBER})\s*(кг|г|мл|л)\b", note):
        return number(m[1]), m[2]
    if name in LIQUIDS:
        return quantity * 250, "мл"
    return quantity * CUP_GRAMS.get(name, 200), "г"


def add(item, quantity, unit):
    scale = {("л", "мл"): 0.001, ("мл", "л"): 1000, ("кг", "г"): 0.001, ("г", "кг"): 1000}
    if unit == item["unit"]:
        item["quantity"] += quantity
    elif (item["unit"], unit) in scale:
        item["quantity"] += quantity * scale[item["unit"], unit]


def parse_piece(piece):
    piece = piece.strip(" .,;*•—–-")
    leading = re.match(r"(за смаком|до смаку|за бажанням|кількість за потребою( для обсмажування)?|трохи|лист)\s+",
                       piece, re.I)
    if leading:
        piece = piece[leading.end():]
    quantity, unit, rest = take_amount(piece)
    name = canonical(rest)
    if not re.search(r"[а-яіїєґa-z]", name, re.I) or name[0].isdigit():
        return None
    if not quantity:
        return {"name": name, "quantity": 0, "unit": UNKNOWN}
    quantity, unit = convert(quantity, unit, name, piece)
    return {"name": name, "quantity": quantity, "unit": unit}


def split_pair(text):
    """"Сіль та перець" is two ingredients; "відвареної та очищеної картоплі" is one."""
    parts = re.split(r"\s+(?:та|і)\s+", text)
    known = [next((n for p, n in ALIASES if p.search(x.lower())), None) for x in parts]
    return parts if len(parts) == 2 and all(known) and known[0] != known[1] else [text]


def parse_line(line):
    """Ingredients found in one raw line; empty for headers, equipment and unreadable lines."""
    text = clean(line).strip(" .;*•—–-")
    text = re.sub(r"^(\d)\s*,\s*(\d)", r"\1.\2", text)
    text = re.sub(r"(\d),(\d)", r"\1.\2", text).replace("/з", "/3")
    if not text or HEADER.search(text) or EQUIPMENT.search(text):
        return []
    # Commas inside brackets are notes, not separate ingredients.
    text = re.sub(r"\(([^)]*)\)", lambda m: "(" + m[1].replace(",", " ") + ")", text)
    text = re.sub(r",\s*(?=(або|чи) )", " ", text)
    text = re.sub(r"(?<=сіль) (?=олія)", ", ", text)
    items = []
    for part in [p for chunk in text.split(",") for p in split_pair(chunk)]:
        head, *extras = part.split("+")
        if extras and not take_amount(head.strip())[2].strip():
            # "100 г + 50 г масла": the name follows the last amount.
            head += " " + take_amount(extras[-1].strip())[2]
        item = parse_piece(head)
        if item:
            items.append(item)
        for extra in extras:
            if re.match(r"\s*\d", extra):
                quantity, unit, _ = take_amount(extra.strip())
                if item and item["quantity"]:
                    add(item, quantity, unit)
            elif (other := parse_piece(extra)) and not extra.strip().startswith("на "):
                items.append(other)
    for item in items:
        item["quantity"] = round(item["quantity"], 3)
        if item["quantity"] == int(item["quantity"]):
            item["quantity"] = int(item["quantity"])
    return items


def clean_title(title):
    title = re.sub(r"\(?\s*[Жж]ива [Уу]країнська [Кк]ухня\s*\)?|\(\s*[Уу]країнська [Кк]ухня\.?\s*\)", " ", clean(title))
    title = re.sub(r"^\s*[Уу]країнська [Кк]ухня\s*:", "", title)
    parts = [p.strip() for p in re.split(r"/|#|\|", title) if p.strip()]
    title = next((p for p in parts if not re.match(r"дуже смачн\w+ страва", p, re.I)), parts[0])
    title = re.split(r"\s[-–—]\s|:\s|[.!]\s*(?=[Уу]країнськ|[Дд]уже|[Рр]ецепт|[Сс]імейн)|!", title)[0]
    title = re.sub(r"\s+[Уу]країнська [Кк]ухня.*$", "", title)
    title = re.sub(r"^(як приготувати|справжній|смачна та корисна)\s+(смачний\s+)?", "", title, flags=re.I).strip(" .,:-")
    title = re.sub(r"\b[А-ЯІЇЄҐ]{2,}\b", lambda m: m[0].lower(), title)
    return title[:1].upper() + title[1:]


def author_name(author):
    """schema.org author: a string, a Person or Organization, or a list; the first name wins."""
    for entry in author if isinstance(author, list) else [author]:
        name = entry.get("name") if isinstance(entry, dict) else entry
        if isinstance(name, str) and (name := html.unescape(name).strip()):
            return name
    return None


# A count of portions or persons only; pieces, weights and cakes are not servings.
SERVINGS = re.compile(r"(?:на\s+)?(\d+)(?:\s*[-–—]\s*(\d+))?\s*(?:порці[яїюй]|особ[аиу]?|осіб|люд(?:ин[аиу]|ей)|персон[аиу]?)\.?", re.I)
MINUTES = re.compile(r"(?:час приготування:\s*)?"
                     r"(?:(?:\d+\s*[-–—]\s*)?(\d+(?:[.,]\d+)?)\s*(?:годин[аиу]?|год\.?)\s*)?"
                     r"(?:(?:(\d+)\s*[-–—]\s*)?(\d+)\s*(?:хвилин[аиу]?|хв\.?))?", re.I)


def servings(text):
    """Integer 1..100, or None; a range takes the upper bound, like quantities."""
    m = SERVINGS.fullmatch(clean(str(text)))
    count = int(m[2] or m[1]) if m else 0
    return count if 1 <= count <= 100 else None


def total_minutes(text):
    """Minutes 1..10080, or None; a range takes the upper bound."""
    m = MINUTES.fullmatch(clean(text))
    total = round(float((m[1] or "0").replace(",", ".")) * 60) + int(m[3] or 0) if m else 0
    return total if 1 <= total <= 10080 else None


def recipe_data(page, url):
    for raw in Selector(page).css('script[type="application/ld+json"]::text').getall():
        data = json.loads(raw, strict=False)
        if data.get("@type") == "Recipe":
            return data
    raise ValueError(f"no Recipe data at {url}")


def details(page, rid, url):
    """The optional fields the page has, and the values that could not be read."""
    data = recipe_data(page, url)
    time = " ".join(Selector(page).css(f'[id="cooking_time_recipe_{rid}"] ::text').getall()).strip()
    fields, unreadable = {}, []
    for field, raw, read in (("author", data.get("author"), author_name),
                             ("servings", data.get("recipeYield"), servings),
                             ("totalMinutes", time or None, total_minutes)):
        if raw is None:
            continue
        if value := read(raw):
            fields[field] = value
        else:
            unreadable.append(f"{field}: {raw!r}")
    return fields, unreadable


def recipe_from_html(page, rid, url, parse=parse_line):
    data = recipe_data(page, url)
    ingredients, skipped = [], []
    for line in data.get("recipeIngredient") or []:
        parsed = parse(line)
        ingredients += parsed
        if not parsed and line.strip():
            skipped.append(line.strip())
    steps = [s["text"].strip() for s in data.get("recipeInstructions") or [] if s.get("text", "").strip()]
    recipe = {"id": f"cookpad-{rid}", "name": clean_title(data["name"]), "imageUrl": data.get("image") or None,
              "sourceUrl": url, "ingredients": ingredients, "steps": steps}
    fields, unreadable = details(page, rid, url)
    return {**recipe, **fields}, skipped + unreadable
