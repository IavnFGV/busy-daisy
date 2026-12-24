"""Session-local clustering and label projection on the system track's sample clock."""

from bisect import bisect_right
from collections import Counter
from dataclasses import dataclass, replace
from itertools import groupby

import numpy as np

from audio import LABEL
from clustering import average_clusters
from segment import RATE
from words import say


UNKNOWN = 'Собеседник ?'
REASONS = {
    'short': say('Слишком короткая реплика', 'The phrase is too short'),
    'clean': say('Мало чистого голоса', 'Too little clean voice'),
    'overlap': say('Говорят двое одновременно', 'Two people speak at once'),
    'threshold': say('Пока нет уверенного совпадения', 'No sure match yet'),
    'tentative': say('Похож на знакомый голос, но совпадение слабое', 'Sounds like a known voice, but the match is weak'),
    'no_speech': say('У начала слова нет метки голоса', 'No voice mark at the start of the word'),
    'neighbor': say('Метка по соседним участкам речи', 'Marked by the neighbouring speech'),
}


@dataclass(frozen=True)
class Span:
    start: int
    end: int
    speaker: int | None
    confidence: float = 0.0
    overlap: bool = False
    reason: str | None = None
    weak: bool = False


@dataclass(frozen=True)
class Observation:
    vector: np.ndarray
    clean: int


@dataclass(frozen=True)
class Fragment:
    start: int
    end: int
    observation: int | None = None
    reason: str | None = None


def runs(mask):
    edges = np.flatnonzero(np.diff(np.r_[False, mask, False]))
    return zip(edges[::2], edges[1::2])


def unit(vector):
    norm = np.linalg.norm(vector)
    return vector / norm if norm else vector


class OnlineDiarization:
    def __init__(self, models, *, step_s=2.0, lookahead_s=1.5, clean_s=1.05, short_s=0.55,
                 clean_score=0.55, cluster_similarity=0.39, min_voice_s=2.4, refresh_s=15.0):
        self.models = models
        self.segment = models.segment
        hop = models.frame_step
        self.step = max(hop, round(step_s * RATE / hop) * hop)
        self.lookahead = max(hop * 2, round(lookahead_s * RATE / hop) * hop)
        self.clean = round(clean_s * RATE)
        self.short = round(short_s * RATE)
        self.clean_score = clean_score
        self.cluster_similarity = cluster_similarity
        self.min_voice = round(min_voice_s * RATE)
        self.refresh = max(self.step, round(refresh_s * RATE))
        self.next_refresh = self.min_voice
        self.audio = np.empty(0, dtype=np.int16)
        self.offset = self.edge = 0
        self.observations = []
        self.fragments = []
        self.members = []
        self.centers = {}
        self.next_id = 1
        self.clustered_count = 0

    @property
    def revision_due(self):
        return self.edge >= self.next_refresh and self.clustered_count < len(self.observations)

    def push(self, pcm, final=False):
        self.audio = np.concatenate((self.audio, pcm))
        end = self.offset + len(self.audio)
        while self.edge < end and (final or self.edge + self.step + self.lookahead <= end):
            next_edge = min(end, self.edge + self.step)
            right = self.edge + self.step + self.lookahead
            origin = right - self.models.window
            pcm = self.audio[max(0, origin) - self.offset:min(end, right) - self.offset]
            pcm = np.pad(pcm, (max(0, -origin), max(0, right - end)))
            batch = self.window(pcm, origin, next_edge) if np.any(pcm) else []
            self.fragments.extend(batch)
            self.edge = next_edge
            yield next_edge, self.render(batch)
        keep = min(end, max(0, self.edge + self.step + self.lookahead - self.models.window))
        self.audio = self.audio[keep - self.offset:]
        self.offset = keep

    def window(self, pcm, origin, edge):
        active, certainty = self.segment(pcm)
        hop = self.models.frame_step
        boundaries = origin + self.models.frame_center - hop // 2 + np.arange(len(active) + 1) * hop
        first = max(0, int(np.searchsorted(boundaries, self.edge, side='right') - 1))
        last = min(len(active), int(np.searchsorted(boundaries, edge)))
        counts = active.sum(axis=1)
        owners = np.full(last - first, -1, dtype=int)
        reasons = np.full(last - first, None, dtype=object)
        for slot in np.flatnonzero(active[first:last].any(axis=0)):
            voiced = active[:, slot]
            clean = voiced & (counts == 1) & (certainty >= self.clean_score)
            # Credit only clean samples from this window's disjoint output range.
            samples = int(np.diff(np.clip(boundaries[first:last + 1], self.edge, edge)) @ clean[first:last])
            observation = None
            if samples:
                # Prefer the part of the slot close to the output edge. Brief
                # pauses are removed, as are all frames with multiple voices.
                lo = max(0, first - round(2 * RATE / hop))
                hi = min(len(active), last + round(1.5 * RATE / hop))
                indices = np.flatnonzero(clean[lo:hi]) + lo
                if len(indices) * hop >= self.clean:
                    max_frames = 3 * RATE // hop
                    center = (first + last) / 2
                    if len(indices) > max_frames:
                        best = np.argsort(abs(indices - center), kind='stable')[:max_frames]
                        indices = np.sort(indices[best])
                    chunks = np.split(indices, np.flatnonzero(np.diff(indices) != 1) + 1)
                    voice = np.concatenate([pcm[max(0, boundaries[c[0]] - origin):
                                               boundaries[c[-1] + 1] - origin] for c in chunks])
                    if len(voice) >= self.clean:
                        observation = len(self.observations)
                        self.observations.append(Observation(self.models.embed(voice), samples))
            for a, b in runs(voiced):
                if b <= first or a >= last:
                    continue
                section = slice(max(a, first) - first, min(b, last) - first)
                owners[section] = observation if observation is not None else -1
                reasons[section] = 'short' if (b - a) * hop < self.short else None
        overlapping = counts[first:last] >= 2
        owners[overlapping] = -1
        reasons[overlapping] = 'overlap'
        result = []
        for (voiced, owner, reason), group in groupby(range(last - first), lambda i: (
                bool(counts[i + first]), int(owners[i]), reasons[i])):
            indices = list(group)
            if voiced:
                start = max(self.edge, int(boundaries[first + indices[0]]))
                end = min(edge, int(boundaries[first + indices[-1] + 1]))
                if start < end:
                    result.append(Fragment(start, end, owner if owner >= 0 else None, reason))
        return result

    def recluster(self, preferred=()):
        self.next_refresh = self.edge + self.refresh
        self.clustered_count = len(self.observations)
        if not self.observations:
            return self.render(self.fragments)
        vectors = np.stack([item.vector for item in self.observations])
        groups = np.ones(len(vectors), dtype=int)
        if len(vectors) > 1:
            groups = average_clusters(vectors, 1 - self.cluster_similarity)
        weights = np.array([item.clean for item in self.observations])
        members = {}
        for index, group in enumerate(groups):
            members.setdefault(group, []).append(index)
        confirmed = [indices for indices in members.values() if weights[indices].sum() >= self.min_voice]
        self.fit(confirmed, vectors, weights, preferred)
        if not self.centers:
            self.next_refresh = self.edge + 2 * self.step
        return self.render(self.fragments)

    def fit(self, groups, vectors, weights, preferred):
        from scipy.optimize import linear_sum_assignment

        old_ids = sorted(set(self.members) - {None})
        columns = {speaker: column for column, speaker in enumerate(old_ids)}
        votes = np.zeros((len(groups), len(old_ids)), dtype=np.int64)
        for cluster, indices in enumerate(groups):
            for index in indices:
                if index < len(self.members) and self.members[index] is not None:
                    votes[cluster, columns[self.members[index]]] += weights[index]
        # Prefer an older number when a merge has equal support. Assignment is
        # one-to-one, so an existing number survives at most one side of a split.
        preference = np.array([speaker in preferred for speaker in old_ids], dtype=np.int64)
        support = votes + (votes > 0) * preference * (weights.sum() + 1)
        rows, cols = linear_sum_assignment(support * (len(old_ids) + 1) - np.arange(len(old_ids)), maximize=True)
        stable = {row: old_ids[col] for row, col in zip(rows, cols) if votes[row, col]}
        self.members = [None] * len(vectors)
        self.centers = {}
        for cluster, indices in enumerate(groups):
            speaker = stable.get(cluster)
            if speaker is None:
                speaker = self.next_id
                self.next_id += 1
            self.centers[speaker] = unit(np.average(vectors[indices], axis=0, weights=weights[indices]))
            for index in indices:
                self.members[index] = speaker

    def classify(self, observation):
        scores = sorted(((float(center @ self.observations[observation].vector), speaker)
                         for speaker, center in self.centers.items()), reverse=True)
        member = self.members[observation] if observation < len(self.members) else None
        if not scores:
            return None, 0.0, 'clean', False
        best, speaker = scores[0]
        second = scores[1] if len(scores) > 1 else (-1.0, None)
        best = min(1.0, max(0.0, best))
        if best >= self.cluster_similarity and best - second[0] < 0.07:
            return member or speaker, best, say(f'Похож на {speaker} и на {second[1]}', f'Sounds like {speaker} and like {second[1]}'), True
        if member is not None:
            return member, best, 'tentative' if member != speaker else None, member != speaker
        if observation >= len(self.members) and best >= max(0.49, self.cluster_similarity + 0.08):
            return speaker, best, None, False
        if best >= self.cluster_similarity:
            return speaker, best, 'tentative', True
        if getattr(self, 'keep_guess', False):
            return speaker, best, 'threshold', True
        return None, best, 'threshold', False

    def render(self, fragments):
        classifications = {}
        spans = []
        for fragment in fragments:
            if fragment.observation is None:
                speaker, score, reason, weak = None, 0.0, 'clean', False
            else:
                if fragment.observation not in classifications:
                    classifications[fragment.observation] = self.classify(fragment.observation)
                speaker, score, reason, weak = classifications[fragment.observation]
            reason = fragment.reason or reason
            if reason == 'short' and speaker is not None:
                weak = True
            spans.append(Span(fragment.start, fragment.end, speaker, score, reason == 'overlap', reason, weak))
        return spans


class SpeakerTimeline:
    def __init__(self):
        self.spans = []
        self.starts = []
        self.names = {}
        self.aliases = {}
        self.manual = set()
        self.revision = 0

    def extend(self, spans):
        self.spans.extend(spans)
        self.starts.extend(span.start for span in spans)

    def replace(self, spans):
        self.spans = spans
        self.starts = [span.start for span in spans]
        self.revision += 1

    def resolve(self, speaker):
        while speaker in self.aliases:
            speaker = self.aliases[speaker]
        return speaker

    def label(self, speaker):
        return self.names.get(speaker, f'Собеседник {speaker}') if speaker is not None else UNKNOWN

    def merge(self, source, target, manual=True):
        source, target = self.resolve(source), self.resolve(target)
        if source == target or (not manual and (source in self.manual or target in self.manual)):
            return False
        self.aliases[source] = target
        if manual:
            if source in self.names and target not in self.names:
                self.names[target] = self.names[source]
            self.manual.add(target)
        return True

    def rename(self, speaker, name):
        speaker = self.resolve(speaker)
        self.names[speaker] = name
        self.manual.add(speaker)

    def at(self, stamp):
        index = bisect_right(self.starts, stamp) - 1
        if index >= 0 and stamp < self.spans[index].end:
            return self.spans[index]
        candidates = []
        following = index + 1
        if following < len(self.spans) and self.starts[following] - stamp <= 0.24 * RATE:
            candidates.append((self.starts[following] - stamp, self.spans[following]))
        if index >= 0 and stamp - self.spans[index].end <= 0.16 * RATE:
            candidates.append((stamp - self.spans[index].end, self.spans[index]))
        if candidates:
            _, span = min(candidates, key=lambda item: item[0])
            return replace(span, weak=True, reason=span.reason or 'neighbor')
        return Span(stamp, stamp, None, reason='no_speech')

    def partition(self, row, *, raw=False):
        words = row['words']
        stamps = [w['start'] for w in words] if words else [row['speech_start']]
        spans = [self.at(round(stamp * RATE)) for stamp in stamps]
        if len(stamps) > 2:
            # Bridge brief holes between already supported labels within one
            # ASR phrase, retaining the overlap flag for simultaneous speech.
            for speaker, indices in groupby(range(len(spans)), lambda i: spans[i].speaker):
                gap = list(indices)
                first, last = gap[0], gap[-1]
                if speaker is None and first > 0 and last + 1 < len(spans) and (
                        stamps[last + 1] - stamps[first - 1] <= 0.85):
                    left, right = spans[first - 1], spans[last + 1]
                    if left.speaker is not None and left.speaker == right.speaker and not (left.weak or right.weak):
                        for i in gap:
                            spans[i] = replace(spans[i], speaker=left.speaker, weak=True)
        parts = []
        for speaker, indices in groupby(range(len(stamps)), lambda i: (
                spans[i].speaker if raw else self.resolve(spans[i].speaker))):
            group = list(indices)
            part = words[group[0]:group[-1] + 1]
            bounds = dict(start=part[0]['start'], end=part[-1]['end']) if part else {}
            weak = speaker is not None and 2 * sum(spans[i].weak for i in group) >= len(group)
            overlap = any(spans[i].overlap for i in group)
            reasons = Counter(spans[i].reason for i in group if spans[i].reason)
            reason = reasons.most_common(1)[0][0] if reasons else None
            parts.append({**row, **bounds, 'words': part,
                          'text': ' '.join(word['text'] for word in part) if part else row['text'],
                          'speaker': self.label(speaker) + ('?' if weak else ''), 'speaker_id': speaker,
                          'speaker_confidence': round(sum(spans[i].confidence for i in group) / len(group), 3),
                          'speaker_level': 'weak' if weak else 'unknown' if speaker is None else 'certain',
                          'speaker_reason': REASONS.get(reason, reason) if weak or speaker is None else None,
                          'speaker_manual': not raw and speaker in self.manual,
                          'overlap': overlap, 'speaker_pending': False})
        # A burst of simultaneous speech can fall between recognized word starts.
        lo = round(row['speech_start'] * RATE)
        hi = round(row['speech_end'] * RATE)
        i = max(0, bisect_right(self.starts, lo) - 1)
        part = 0
        covered_overlap = {(span.start, span.end) for span in spans if span.overlap}
        while i < len(self.spans) and self.spans[i].start < hi:
            span = self.spans[i]
            i += 1
            if span.overlap and span.end > lo and (span.start, span.end) not in covered_overlap:
                while part + 1 < len(parts) and parts[part + 1]['start'] * RATE <= span.start:
                    part += 1
                parts[part]['overlap'] = True
        return parts


def default_speaker(row, pending=False):
    return {**row, 'speaker': LABEL[row['track']], 'speaker_id': None,
            'speaker_confidence': 1.0 if row['track'] == 'mic' else None,
            'speaker_level': None, 'speaker_reason': None,
            'speaker_manual': False, 'overlap': False, 'speaker_pending': pending}
