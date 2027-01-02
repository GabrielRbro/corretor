"""Gera dicionarios/frases.bin: quais palavras costumam vir depois de quais, em conversa e em texto escrito.

  python gerar_frases.py <pasta dicionarios> <por.txt> <sentence-collector.txt> <clones dos UD_Portuguese-*>...

por.txt: pares do Tatoeba (manythings.org/anki). sentence-collector.txt: frases do Common Voice em português.
Uma em cada 40 frases fica de fora, para medir a qualidade (grava em /tmp/frases_teste.txt, e as
outras em /tmp/frases_treino.txt, que o TreinarDuvidas usa).

Formato (little-endian): int32 palavras, pares, trios; as palavras em UTF-8, uma por linha, com int32 do tamanho antes;
float32 recuo[palavras]; uint64 par[], float32 chance[], float32 recuo[]; uint64 trio[], float32 chance[].
Chaves em ordem crescente: a<<20|b e a<<40|b<<20|c. "Recuo" é quanto sobra para palavras nunca vistas naquele contexto.
"""
import collections, glob, re, struct, sys, zlib
import array

folder, tatoeba, voice, treebanks = sys.argv[1], sys.argv[2], sys.argv[3], sys.argv[4:]
TOKEN = re.compile(r"[^\W\d_]+(?:['’-][^\W\d_]+)*|\d+|[,.;:!?()]")
D2, D3 = 0.75, 0.85


def texts():
    seen = set()
    for line in open(tatoeba, encoding="utf8"):
        english, text = line.split("\t")[:2]
        if text not in seen:
            seen.add(text)
            yield zlib.crc32(english.encode()) % 40 == 0, text
    for line in open(voice, encoding="utf8"):
        yield zlib.crc32(line.encode()) % 40 == 0, line.strip()
    for treebank in treebanks:
        for path in sorted(glob.glob(f"{treebank}/*.conllu")):
            for line in open(path, encoding="utf8"):
                if line.startswith("# text = "):
                    yield "-test" in path, line[9:].strip()


ones, twos, threes = collections.Counter(), collections.Counter(), collections.Counter()
contexts1, contexts2 = collections.Counter(), collections.Counter()
# Nomes dos exemplos do Tatoeba, que aparecem em um terço das frases: viram "@", que vale para qualquer nome
NAMES = {"tom", "mary", "maria", "john", "tomás"}
with open("/tmp/frases_teste.txt", "w", encoding="utf8") as held, open("/tmp/frases_treino.txt", "w", encoding="utf8") as kept:
    for test, text in texts():
        if test:
            held.write(text + "\n")
            continue
        kept.write(text + "\n")
        words = ["^", "^"] + ["#" if w.isdigit() else "@" if w in NAMES else w for w in TOKEN.findall(text.lower())]
        for i in range(2, len(words)):
            a, b, c = words[i - 2 : i + 1]
            ones[c] += 1
            twos[b, c] += 1
            threes[a, b, c] += 1
            contexts1[b] += 1
            contexts2[a, b] += 1

vocabulary = ["^"] + sorted(w for w, n in ones.items() if n >= 2)
number = {w: i for i, w in enumerate(vocabulary)}
assert len(number) < 1 << 20
pairs, kept1 = [], collections.Counter()
for (a, b), n in twos.items():
    if a in number and b in number and (n >= 2 or contexts1[a] < 50):
        p = (n - D2) / contexts1[a]
        kept1[a] += p
        pairs.append((number[a] << 20 | number[b], p, a, b))
trios, kept2 = [], collections.Counter()
for (a, b, c), n in threes.items():
    if n >= 2 and a in number and b in number and c in number:
        p = (n - D3) / contexts2[a, b]
        kept2[a, b] += p
        trios.append((number[a] << 40 | number[b] << 20 | number[c], p))
pairs.sort()
trios.sort()
with open(f"{folder}/frases.bin", "wb") as out:
    text = "\n".join(vocabulary).encode("utf8")
    out.write(struct.pack("<4i", len(vocabulary), len(pairs), len(trios), len(text)) + text)
    array.array("f", (1 - kept1[w] for w in vocabulary)).tofile(out)
    array.array("Q", (p[0] for p in pairs)).tofile(out)
    array.array("f", (p[1] for p in pairs)).tofile(out)
    array.array("f", (1 - kept2[p[2], p[3]] for p in pairs)).tofile(out)
    array.array("Q", (t[0] for t in trios)).tofile(out)
    array.array("f", (t[1] for t in trios)).tofile(out)
print(f"{sum(ones.values())} palavras; {len(vocabulary)} distintas, {len(pairs)} pares, {len(trios)} trios")
