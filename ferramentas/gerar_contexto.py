"""Gera dicionarios/concordancia.txt, dicionarios/pares_pt.txt e dicionarios/nomes.txt. Só é preciso rodar para atualizar os dados.

  python gerar_contexto.py <pasta dicionarios> <clone do MorphoBr> <clones dos UD_Portuguese-*>...

concordancia.txt: palavra, gênero (m, f ou -), número (s, p ou -), "v" se também pode ser verbo, plural
nomes.txt: nomes próprios que o dicionário também aceita em minúsculas ("maria", "brasil")
pares_pt.txt: duas palavras seguidas e quantas vezes aparecem juntas (só pares vistos 3 vezes ou mais)
"""
import collections, glob, re, sys

folder, morpho, treebanks = sys.argv[1], sys.argv[2], sys.argv[3:]
known = {l.rsplit(" ", 1)[0].lower() for l in open(f"{folder}/frequencia_pt.txt", encoding="utf8")}


def entries(kind):
    for path in glob.glob(f"{morpho}/{kind}/*.dict"):
        for line in open(path, encoding="utf8"):
            form, _, analysis = line.strip().partition("\t")
            if analysis:
                yield form, analysis.split("+")


# --- gênero e número ---
genders, numbers, plurals = (collections.defaultdict(set) for _ in range(3))
by_lemma = collections.defaultdict(set)
forms = collections.defaultdict(set)
for kind in ("nouns", "adjectives"):
    for form, a in entries(kind):
        lemma, pos = a[0], a[1]
        gender = next((g for g in ("M", "F") if g in a), "-")
        number = next((n for n in ("SG", "PL") if n in a), "-")
        if number == "PL":
            by_lemma[lemma, pos, gender].add(form)
        if form in known:
            genders[form].add(gender)
            numbers[form].add(number)
            forms[form].add((lemma, pos, gender))
verbs = {form for form, a in entries("verbs") if form in known}
# O MorphoBr lista só os irregulares por extenso; dos regulares, geramos as formas que se confundem com nomes
endings = {
    "ar": "o a as am amos e es em emos ei ou ava avas avam aram asse ar",
    "er": "o e es em emos i eu ia ias iam a as am er",
    "ir": "o e es em imos i iu ia ias iam a as am ir",
}
for path in glob.glob(f"{morpho}/lexicon/verbs/*.tsv"):
    for line in open(path, encoding="utf8"):
        lemma = line.split("\t")[0].strip()
        for ending in endings.get(lemma[-2:], "").split():
            if lemma[:-2] + ending in known:
                verbs.add(lemma[:-2] + ending)

with open(f"{folder}/concordancia.txt", "w", encoding="utf8", newline="\n") as out:
    for form in sorted(genders):
        gender = next(iter(genders[form])).lower() if len(genders[form]) == 1 else "-"
        number = {"SG": "s", "PL": "p"}.get(next(iter(numbers[form])), "-") if len(numbers[form]) == 1 else "-"
        plural = ""
        if number == "s":
            options = sorted({p for key in forms[form] for p in by_lemma[key] if p in known})
            plural = options[0] if len(options) == 1 else ""
        out.write(f"{form} {gender} {number} {'v' if form in verbs else '-'} {plural}".rstrip() + "\n")

# --- palavras vizinhas ---
word = re.compile(r"[a-záàãâéêíóõôúüç][a-záàãâéêíóõôúüç'\-]*$")
pairs = collections.Counter()
for treebank in treebanks:
    for path in glob.glob(f"{treebank}/*.conllu"):
        if "-test" in path:
            continue  # reservado para medir a qualidade
        previous, skip = None, 0
        for line in open(path, encoding="utf8"):
            if line.startswith("#"):
                continue
            cols = line.rstrip("\n").split("\t")
            if len(cols) < 2:
                previous, skip = None, 0
                continue
            if "." in cols[0]:
                continue
            if "-" in cols[0]:  # contração: "da" aparece inteira aqui e depois como "de" + "a"
                skip = int(cols[0].split("-")[1])
            elif int(cols[0]) <= skip:
                continue
            current = cols[1].lower()
            current = current if word.match(current) else None
            if previous and current:
                pairs[previous, current] += 1
            previous = current
with open(f"{folder}/pares_pt.txt", "w", encoding="utf8", newline="\n") as out:
    for (a, b), n in sorted(pairs.items(), key=lambda p: (-p[1], p[0])):
        if n >= 3:
            out.write(f"{a} {b} {n}\n")

# --- nomes próprios ---
as_name, as_word = collections.Counter(), collections.Counter()
for treebank in treebanks:
    for path in glob.glob(f"{treebank}/*.conllu"):
        if "-test" in path:
            continue
        for line in open(path, encoding="utf8"):
            cols = line.rstrip("\n").split("\t")
            if len(cols) < 4 or not cols[0].isdigit():
                continue
            form, first = cols[1], cols[0] == "1"
            if form.islower():
                as_word[form] += 1
            elif form.istitle() and form.isalpha() and cols[3] == "PROPN" and not first:
                as_name[form.lower()] += 1

# Conhecidos demais para depender do acaso dos textos
common = """
ana maria joão josé antônio francisco carlos paulo pedro lucas luiz luís marcos gabriel rafael daniel marcelo bruno eduardo
felipe rodrigo manoel mateus matheus andré fernando fábio leonardo gustavo guilherme leandro tiago thiago ricardo márcio
jorge sebastião alexandre roberto edson diego vitor sérgio cláudio vinícius henrique hugo caio davi enzo murilo otávio renato
adriana juliana márcia fernanda patrícia aline sandra camila amanda bruna jéssica letícia júlia luciana vanessa mariana gabriela
vera larissa cláudia beatriz rita sônia renata simone luana carolina débora raquel tatiane cristina isabela helena sofia laura
manuela valentina lívia lorena rafaela natália bianca priscila michele daniela paula tereza alice cecília eloísa
silva souza oliveira ferreira pereira almeida nascimento carvalho araújo ribeiro gonçalves barbosa fernandes rodrigues
brasil portugal argentina uruguai paraguai chile peru colômbia venezuela bolívia equador méxico canadá alemanha frança itália
espanha inglaterra japão rússia índia austrália europa áfrica ásia
brasília curitiba florianópolis salvador recife fortaleza manaus belém goiânia cuiabá maceió aracaju teresina gramado
paraná pernambuco ceará maranhão pará amazonas goiás tocantins rondônia roraima sergipe alagoas paraíba piauí
google microsoft facebook instagram netflix spotify android samsung motorola uber nubank
""".split()
# Palavras do dia a dia que também são nome: na dúvida, ficam como estão
ambiguous = set("""
porto alegre salvador fortaleza recife gramado natal rosa costa lima leão campos santos nascimento peru vera
acre alfa almirante alvorada aires amaro anjos arquidiocese assine atlético barracuda bella bento brejo british bueno bureau
cabernet cachoeira campina carneiro cascavel catar clemente comité copa correia covas cruz cuca ella espíritos evangelho falcão
faro fausto figueira focus fontana gaga gaia ganso gazeta irma lange lemos libertadores lies light live lowe machado magazine
magno mali mano marfim marin marques medina milan miss moreno moro mota neves nobel noel nogueira olimpíada oriente pacífico
palmeiras pato pepe pérola pinheiro pinheiros pinto pires planalto playboy prado rego república rosário series trindade unidos
""".split())

names = {w for w, n in as_name.items() if n >= 4 and as_word[w] * 25 <= n and len(w) >= 4 and w in known} | set(common)
with open(f"{folder}/nomes.txt", "w", encoding="utf8", newline="\n") as out:
    out.write("\n".join(w[0].upper() + w[1:] for w in sorted(names - ambiguous)) + "\n")
