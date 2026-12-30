"""Opens the files FeatureTests exported with other programs' readers. Usage: check_exports.py <out folder>  (needs openpyxl, pypdf)"""
import csv, datetime, glob, html.parser, os, sys
import openpyxl, pypdf
out = sys.argv[1]
names = {"big.mp4", "old.doc", "report.txt", "=1+1, x.txt", "日本語 ünï 한국어 😀.txt", "scratch.bin", "left.tmp", "no_extension"}

ws = openpyxl.load_workbook(os.path.join(out, "sample.xlsx")).active
rows = list(ws.iter_rows(min_row=6, values_only=True))
assert {r[0] for r in rows} == names and len(rows) == 9, rows
assert rows[0][1] == 5000000 and isinstance(rows[0][2], datetime.datetime), rows[0]
assert all(c.data_type != "f" for r in ws.iter_rows() for c in r), "a file name became a formula"

rows = list(csv.reader(open(os.path.join(out, "sample.csv"), encoding="utf-8-sig", newline="")))
assert len(rows) == 10 and {r[0].lstrip("'") for r in rows[1:]} == names and rows[1][1] == "5000000", rows

class Cells(html.parser.HTMLParser):
    n = 0
    def handle_starttag(self, t, a): self.n += t == "td"
p = Cells(); p.feed(open(os.path.join(out, "sample.html"), encoding="utf-8-sig").read()); assert p.n == 36, p.n

text = "".join(pg.extract_text() for pg in pypdf.PdfReader(os.path.join(out, "sample.pdf"), strict=True).pages)
for n in ["big.mp4", "日本語", "한국어", "ünï", "Largest files"]: assert n in text, (n, text)
long = pypdf.PdfReader(os.path.join(out, "long.pdf"), strict=True)
assert "folder 9999" in long.pages[-1].extract_text().replace("\n", " ") , "last row missing"
for f in glob.glob(os.path.join(out, "*.pdf")): assert len(pypdf.PdfReader(f, strict=True).pages) > 0
for f in glob.glob(os.path.join(out, "*.xlsx")): openpyxl.load_workbook(f)
print("exports ok;", len(long.pages), "pages in the long PDF")
