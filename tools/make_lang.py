"""Translations live in src/PDM.Core/lang/<culture>.json: English text -> translated text.

python tools/make_lang.py          writes the extension's _locales and installer/languages.iss from them
python tools/make_lang.py --keys   prints every English text that needs a translation, as JSON
"""
import json
import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
LANG = ROOT / "src/PDM.Core/lang"
LOCALES = ROOT / "extension/_locales"
CATEGORIES = ["General", "Compressed", "Documents", "Music", "Programs", "Video"]
DELETE_DATA = "Also delete the download list, settings and unfinished downloads?\n\nFinished files are always kept."
# Chrome's name where it differs from the .NET culture.
CHROME = {"pt": "pt_PT", "pt-BR": "pt_BR", "zh-Hans": "zh_CN", "zh-Hant": "zh_TW"}
# The languages Inno Setup has official translations for.
INNO = {
    "ar": "Arabic", "bg": "Bulgarian", "ca": "Catalan", "cs": "Czech", "da": "Danish", "de": "German", "es": "Spanish",
    "fi": "Finnish", "fr": "French", "he": "Hebrew", "hu": "Hungarian", "it": "Italian", "ja": "Japanese", "ko": "Korean",
    "nl": "Dutch", "no": "Norwegian", "pl": "Polish", "pt": "Portuguese", "pt-BR": "BrazilianPortuguese", "ru": "Russian",
    "sk": "Slovak", "sl": "Slovenian", "sv": "Swedish", "ta": "Tamil", "th": "Thai", "tr": "Turkish", "uk": "Ukrainian",
}


def english_messages():
    return json.loads((LOCALES / "en/messages.json").read_text("utf-8"))


def keys():
    found = list(CATEGORIES)
    for file in sorted((ROOT / "src").rglob("*.cs")):
        if "obj" not in file.parts:
            found += [json.loads(f'"{t}"') for t in re.findall(r'\bL\.[TF]\("((?:[^"\\]|\\.)+)"', file.read_text("utf-8-sig"))]
    found += [m["message"] for m in english_messages().values()]
    return list(dict.fromkeys([*found, DELETE_DATA]))


def main():
    texts = {f.stem: json.loads(f.read_text("utf-8")) for f in sorted(LANG.glob("*.json"))}
    for code, t in texts.items():
        folder = LOCALES / CHROME.get(code, code)
        folder.mkdir(exist_ok=True)
        messages = {k: {"message": t.get(m["message"], m["message"])} for k, m in english_messages().items()}
        (folder / "messages.json").write_text(json.dumps(messages, ensure_ascii=False, indent=2) + "\n", "utf-8")

    setup = ["; Written by tools/make_lang.py", "[Languages]", 'Name: "en"; MessagesFile: "compiler:Default.isl"']
    custom = ["[CustomMessages]", "DeleteData=" + DELETE_DATA.replace("\n", "%n")]
    for code, name in INNO.items():
        if code in texts:
            inno = code.replace("-", "_")
            setup.append(f'Name: "{inno}"; MessagesFile: "compiler:Languages\\{name}.isl"')
            custom.append(f"{inno}.DeleteData=" + texts[code][DELETE_DATA].replace("\n", "%n"))
    (ROOT / "installer/languages.iss").write_text("\n".join([*setup, "", *custom, ""]), "utf-8-sig")


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    print(json.dumps(keys(), ensure_ascii=False, indent=1)) if "--keys" in sys.argv else main()
