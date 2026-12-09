"""Page/name index and once-per-note parsing, shared by classifier and audit."""
from __future__ import annotations

from collections import defaultdict
from .electrical import net_pages


class AnnotationIndex:
    def __init__(self, model):
        from .impedance import parse_impedance, parse_signal_rate, relevant_note, RATING_CONTEXT
        self.model = model
        self.by_net = defaultdict(list)
        self.by_page = defaultdict(list)
        self.mentioned = {}
        self.parsed = {}
        self.rates = {}
        self.relevant = {}
        trie = {}
        names = defaultdict(set)
        nets = {n.id: n for n in model.nets}
        for net in model.nets:
            for name in {net.display_name, net.name, *net.aliases} - {""}:
                key = name.casefold()
                names[key].add(net.id)
                node = trie
                for char in key:
                    node = node.setdefault(char, {})
                node.setdefault(None, set()).add(net.id)
        for index, note in enumerate(model.annotations):
            self.by_page[note.page].append(index)
            text = note.text.casefold()
            mentioned = set()
            for start in range(len(text)):
                if start and (text[start - 1].isalnum() or text[start - 1] == "_"):
                    continue
                node = trie
                for end in range(start, len(text)):
                    node = node.get(text[end])
                    if node is None:
                        break
                    if None in node and (end + 1 == len(text) or not (text[end + 1].isalnum() or text[end + 1] == "_")):
                        mentioned.update(node[None])
            mentioned = {id for id in mentioned if not note.page or note.page in net_pages(nets[id])}
            self.mentioned[index] = mentioned
            associated = set().union(*(names.get(n.casefold(), set()) for n in note.net_names)) if note.net_names else mentioned
            for id in associated:
                if not note.page or note.page in net_pages(nets[id]):
                    self.by_net[id].append(index)
            self.parsed[index] = (parse_impedance(note.text, allow_bare=False),
                                  parse_impedance(note.text, property_value=True, allow_bare=False))
            self.rates[index] = (None, None) if RATING_CONTEXT.search(note.text) else parse_signal_rate(note.text)
            self.relevant[index] = relevant_note(note.text)

    def notes(self, net_id):
        return self.by_net.get(net_id, [])
