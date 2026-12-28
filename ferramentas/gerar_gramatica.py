"""Gera dicionarios/gramatica.txt: o que o Corretor sabe sobre a ordem das palavras em português.

  python gerar_gramatica.py <pasta dicionarios> <clones dos UD_Portuguese-*>...

Cada palavra dos textos anotados vira uma etiqueta (substantivo feminino plural, verbo na 3ª pessoa...).
O arquivo guarda, em contagens:
  T  as etiquetas                          T <etiqueta> <vezes>
  S  três etiquetas seguidas               S <a> <b> <c> <vezes>      (números das etiquetas; -1 = começo)
  W  que etiquetas cada palavra recebe     W <palavra> <etiqueta>:<vezes> ...
  F  o mesmo por final de palavra          F <final> <etiqueta>:<vezes> ...
  P  duas palavras seguidas                P <a> <b> <vezes>          (^ = começo da frase)
"""
import collections, glob, sys

folder, treebanks = sys.argv[1], sys.argv[2:]
C = collections.Counter


def tag(cols):
    f = dict(x.split("=") for x in cols[5].split("|") if "=" in x)
    pos = cols[3]
    gender = f.get("Gender", "-")[0].lower()
    number = {"Sing": "s", "Plur": "p"}.get(f.get("Number"), "-")
    if pos in ("NOUN", "ADJ", "DET", "PRON", "NUM"):
        person = f.get("Person", "3") if pos == "PRON" else "3"  # "nós" pede "achamos"; "eles", "acham"
        return pos + gender + number + (person if person in "12" else "")
    if pos in ("VERB", "AUX"):
        form = f.get("VerbForm", "Fin")
        if form == "Fin":
            return f"{pos}F{f.get('Person', '-')}{number}" + ("S" if f.get("Mood") == "Sub" else "")
        return f"{pos}P{gender}{number}" if form == "Part" else pos + form[0]
    if pos == "PUNCT":
        return cols[1] if cols[1] in ",.;:!?()" else pos
    return pos


def sentences(path):
    out, joined, parts = [], None, []
    for line in open(path, encoding="utf8"):
        line = line.rstrip("\n")
        if not line:
            if out:
                yield out
            out, joined = [], None
        elif line[0] != "#":
            cols = line.split("\t")
            if "." in cols[0]:
                continue
            if "-" in cols[0]:  # contração: "da" é uma palavra só, com etiqueta dupla
                joined, parts = (int(cols[0].split("-")[1]), cols[1].lower()), []
            elif joined:
                parts.append(tag(cols))
                if int(cols[0]) == joined[0]:
                    out.append((joined[1], "+".join(parts)))
                    joined = None
            else:
                out.append((cols[1].lower(), tag(cols)))
    if out:
        yield out


words, tags, triples, pairs = collections.defaultdict(C), C(), C(), C()
for treebank in treebanks:
    for path in sorted(glob.glob(f"{treebank}/*.conllu")):
        if "-test" in path:
            continue  # reservado para medir a qualidade
        for sentence in sentences(path):
            a = b = previous = "^"
            for word, t in sentence:
                words[word][t] += 1
                tags[t] += 1
                triples[a, b, t] += 1
                pairs[previous, word] += 1
                a, b, previous = b, t, word

endings = collections.defaultdict(C)
for word, counts in words.items():
    if sum(counts.values()) <= 5 and word.isalpha():
        for size in range(1, 5):
            endings[word[-size:]].update(counts)

number = {t: i for i, (t, _) in enumerate(tags.most_common())}
number["^"] = -1
top = lambda counts, n: " ".join(f"{number[t]}:{c}" for t, c in counts.most_common(n))
clean = lambda w: " " not in w and "\u00a0" not in w
with open(f"{folder}/gramatica.txt", "w", encoding="utf8", newline="\n") as out:
    for t, c in tags.most_common():
        out.write(f"T {t} {c}\n")
    for (a, b, c), n in triples.items():
        out.write(f"S {number[a]} {number[b]} {number[c]} {n}\n")
    for word, counts in words.items():
        if sum(counts.values()) >= 2 and clean(word):
            out.write(f"W {word} {top(counts, 6)}\n")
    for ending, counts in endings.items():
        if sum(counts.values()) >= 10:
            out.write(f"F {ending} {top(counts, 6)}\n")
    for (a, b), n in pairs.items():
        if n >= 2 and clean(a) and clean(b):
            out.write(f"P {a} {b} {n}\n")
