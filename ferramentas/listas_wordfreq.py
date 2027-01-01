"""Exporta as listas do pacote wordfreq (pip install wordfreq) para o GerarFrequencia.

  python listas_wordfreq.py <pasta de saída>      cria wordfreq_pt.txt e wordfreq_en.txt
Cada linha: palavra, vezes por bilhão de palavras no próprio idioma, e no outro.
"""
import sys, wordfreq

for lang, other in (("pt", "en"), ("en", "pt")):
    with open(f"{sys.argv[1]}/wordfreq_{lang}.txt", "w", encoding="utf8", newline="\n") as out:
        for word in wordfreq.top_n_list(lang, 400_000, "best"):
            out.write(f"{word} {wordfreq.word_frequency(word, lang) * 1e9:.0f} {wordfreq.word_frequency(word, other) * 1e9:.0f}\n")
