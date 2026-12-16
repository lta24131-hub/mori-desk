"""Local M2M100 translation. One JSON line per request on private stdio."""
import json
import os
from pathlib import Path
import re
import sys
import threading

ROOT = Path(__file__).resolve().parent
sys.path.insert(0, str(ROOT / "runtime" / "packages"))
# Keep the detector's small matrix operations off the inference thread pool.
os.environ["OPENBLAS_NUM_THREADS"] = "1"
from py3langid.langid import LanguageIdentifier, MODEL_FILE
import ctranslate2
import sentencepiece

# Windows builds of SentencePiece open filenames through a narrow API.
# Keep the directory Unicode in Python and pass ASCII paths to native code.
MODEL = Path("models") / "m2m"
MAX_REQUEST = 400000
MAX_REPLY = 1048576
MAX_PIECES = 160
LANGUAGES = frozenset("""
af am ar ast az ba be bg bn br bs ca ceb cs cy da de el en es et fa ff fi fr fy ga gd gl
gu ha he hi hr ht hu hy id ig ilo is it ja jv ka kk km kn ko lb lg ln lo lt lv mg mk ml mn
mr ms my ne nl no ns oc or pa pl ps pt ro ru sd si sk sl so sq sr ss su sv sw ta th tl tn
tr uk ur uz vi wo xh yi yo zh zu
""".split())
# On a short menu label a full 139-way classifier overfits the spelling
# of names. Rank common Latin-script languages first in that case.
SHORT_LATIN = frozenset("en pt es fr de it nl pl tr vi id".split())
BREAKS = re.compile(r"(\r\n?|\n|(?<=[.!?])\s+|(?<=[。！？])(?=\S))")
LATIN = re.compile("[A-Za-zÀ-ɏ]")
HAN = re.compile("[\u3400-\u9fff]")
SCRIPTS = (("[\u3041-\u30ff]", "ja"), ("[\uac00-\ud7af\u1100-\u11ff]", "ko"),
           ("[\u0e00-\u0e7f]", "th"), ("[\u0590-\u05ff]", "he"))


class Translator:
    def __init__(self):
        self.encoder = sentencepiece.SentencePieceProcessor(
            model_file=str(MODEL / "sentencepiece.bpe.model"))
        self.model = ctranslate2.Translator(
            str(MODEL), device="cpu", compute_type="int8",
            inter_threads=1, intra_threads=min(4, os.cpu_count() or 1))
        self.identifier = None

    def language(self, text):
        for pattern, language in SCRIPTS:
            if re.search(pattern, text):
                return language
        latin = len(LATIN.findall(text))
        han = len(HAN.findall(text))
        if han and (han >= latin or latin < 3):
            return "zh"
        if self.identifier is None:
            self.identifier = LanguageIdentifier.from_model_file(MODEL_FILE, norm_probs=True)
        short = latin and latin < 36 and all(not c.isalpha() or LATIN.match(c) for c in text)
        ranked = self.identifier.rank(text)
        if short:
            candidates = [(code, score) for code, score in ranked if code in SHORT_LATIN]
            code, score = candidates[0]
            weight = sum(value for _, value in candidates)
            if score < 0.35 * weight or not weight:
                return "en"
            return code
        return next((code for code, _ in ranked if code in LANGUAGES), "en")

    def translate(self, texts, target):
        if target not in ("en", "zh") or not isinstance(texts, list) or not 1 <= len(texts) <= 500:
            raise ValueError()
        if any(not isinstance(t, str) or not t.strip() or len(t) > 10000 for t in texts):
            raise ValueError()
        if sum(map(len, texts)) > 50000:
            raise ValueError()
        layouts, queue, slots = [], [], []
        for text in texts:
            layout = []
            layouts.append(layout)
            for part in BREAKS.split(text):
                if not part or not any(c.isalpha() for c in part):
                    layout.append(part)
                    continue
                source = self.language(part)
                if source == target and (target == "en" or not LATIN.search(part)):
                    layout.append(part)
                    continue
                tokens = self.encoder.encode(part, out_type=str)
                if not tokens:
                    raise ValueError()
                while tokens:
                    count = min(len(tokens), MAX_PIECES)
                    if count < len(tokens):
                        # Prefer a token that starts a word. No input is discarded.
                        for pos in range(count, count // 2, -1):
                            if tokens[pos].startswith("▁"):
                                count = pos
                                break
                    queue.append(["__" + source + "__"] + tokens[:count] + ["</s>"])
                    slots.append((layout, len(layout)))
                    layout.append(None)
                    tokens = tokens[count:]
                    if tokens and target == "en":
                        layout.append(" ")
        # A language prefix is part of the model protocol. Never let an output
        # from one region fill the slot of another, even for duplicate strings.
        prefix = "__" + target + "__"
        for start in range(0, len(queue), 8):
            batch = queue[start:start+8]
            limit = min(512, max(48, 4 * max(map(len, batch))))
            results = self.model.translate_batch(
                batch, target_prefix=[[prefix] for _ in batch], beam_size=3,
                max_input_length=MAX_PIECES + 2, max_decoding_length=limit,
                repetition_penalty=1.05, replace_unknowns=True)
            for offset, result in enumerate(results):
                pieces = result.hypotheses[0]
                if not pieces or pieces[0] != prefix or len(pieces) >= limit or "<unk>" in pieces:
                    raise ValueError()
                value = self.encoder.decode(pieces[1:]).replace("▁", " ").strip()
                if not value:
                    raise ValueError()
                layout, index = slots[start + offset]
                layout[index] = value
        return ["".join(layout) for layout in layouts]


def serve():
    os.chdir(ROOT)
    engine = None
    while True:
        raw = sys.stdin.buffer.readline(MAX_REQUEST + 1)
        if not raw or len(raw) > MAX_REQUEST or not raw.endswith(b"\n"):
            return
        alarm = threading.Timer(100, lambda: os._exit(3))
        alarm.daemon = True
        alarm.start()
        try:
            request = json.loads(raw.decode("utf-8"))
            if engine is None:
                engine = Translator()
            translated = engine.translate(request["texts"], request["target"])
            reply = json.dumps({"translations": translated}, ensure_ascii=False).encode("utf-8")
            if len(reply) > MAX_REPLY:
                raise ValueError()
            sys.stdout.buffer.write(reply + b"\n")
            sys.stdout.buffer.flush()
            del raw, request, translated, reply
        except Exception:
            sys.stdout.buffer.write(b'{"error":"local"}\n')
            sys.stdout.buffer.flush()
            return
        finally:
            alarm.cancel()


if __name__ == "__main__":
    serve()
