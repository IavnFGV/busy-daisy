"""Numerical comparison with the exclusive labels of local Community-1."""

import json

import numpy as np

from segment import RATE


def evaluate(original, revised, spans, reference=None):
    rows = [r for r in revised if r['track'] == 'system']
    words = [(w['start'], r['speaker_id']) for r in rows for w in r['words']]
    known = [label for _, label in words if label is not None]
    stream = [s for s in spans if s.speaker is not None]
    reconstructed = {}
    for row in revised:
        reconstructed.setdefault(row['utterance_id'], []).extend(row['words'])
    word_mismatches = sum(r['words'] != reconstructed.get(r['utterance_id'], []) for r in original)
    result = dict(speakers=len({s.speaker for s in stream}), speakers_with_words=len(set(known)),
                  utterances_before=sum(r['track'] == 'system' for r in original), utterances_after=len(rows),
                  words=len(words), unknown_words=sum(r['speaker_confidence'] is not None and r['speaker_id'] is None
                                                      for r in rows for _ in r['words']),
                  weak_words=sum(len(r['words']) for r in rows if r.get('speaker_level') == 'weak'),
                  weak_utterances=sum(r.get('speaker_level') == 'weak' for r in rows),
                  unknown_utterances=sum(r.get('speaker_level') == 'unknown' for r in rows),
                  fallback_words=sum(len(r['words']) for r in rows if r['speaker_confidence'] is None
                                     and not r.get('speaker_manual')),
                  words_in_overlap_parts=sum(len(r['words']) for r in rows if r['overlap']),
                  overlap_s=round(sum(s.end - s.start for s in spans if s.overlap) / RATE, 3),
                  utterances_with_changed_words=word_mismatches,
                  speaker_changes=sum(left != right for left, right in zip(known, known[1:])))
    result['unknown_word_pct'] = round(100 * result['unknown_words'] / len(words), 3) if words else None
    result['weak_word_pct'] = round(100 * result['weak_words'] / len(words), 3) if words else None
    if reference is None:
        return result
    expected = json.loads(reference.read_text(encoding='utf-8'))
    from scipy.optimize import linear_sum_assignment

    rate = 100
    length = max(1, round(expected['duration_s'] * rate))
    labels = np.zeros(length, dtype=int)
    online = labels.copy()
    speech = labels.astype(bool)
    overlap = speech.copy()
    reference_active = labels.copy()
    for start, end, speaker in expected['exclusive']:
        labels[round(start * rate):round(end * rate)] = speaker
    for start, end, _ in expected['tracks']:
        reference_active[round(start * rate):round(end * rate)] += 1
    for span in spans:
        lo, hi = round(span.start * rate / RATE), round(span.end * rate / RATE)
        speech[lo:hi] = True
        online[lo:hi] = span.speaker or 0
        overlap[lo:hi] = span.overlap
    contingency = np.zeros((online.max() + 1, expected['speakers'] + 1), dtype=int)
    np.add.at(contingency, (online, labels), 1)
    ix, iy = linear_sum_assignment(contingency[1:, 1:], maximize=True)
    mapping = np.zeros(len(contingency), dtype=int)
    for i, j in zip(ix + 1, iy + 1):
        if contingency[i, j]:
            mapping[i] = j
    ref_speech = labels > 0
    mapped = mapping[online]
    count = int(ref_speech.sum())
    missed = int((ref_speech & ~speech).sum())
    different = int((ref_speech & (labels != mapped)).sum())
    single_match = np.bincount(labels[speech & ref_speech], minlength=expected['speakers'] + 1).max()
    matched, reference_words = 0, 0
    same_reference_switches = 0
    previous_truth = previous_speaker = None
    for start, speaker in words:
        position = min(length - 1, max(0, round(start * rate)))
        truth = int(labels[position])
        if truth:
            reference_words += 1
            matched += int(speaker is not None and 0 < speaker < len(mapping) and truth == mapping[speaker])
            if speaker is not None:
                same_reference_switches += previous_truth == truth and previous_speaker != speaker
                previous_truth, previous_speaker = truth, speaker

    def mixed(utterances):
        total = 0
        for row in utterances:
            if row['track'] == 'system':
                positions = [min(length - 1, max(0, round(w['start'] * rate))) for w in row['words']]
                total += len(set(labels[np.array(positions, dtype=int)]) - {0}) >= 2
        return total

    return dict(result, reference_speakers=expected['speakers'], reference_speech_s=count / rate,
                wrong_reference_s=different / rate, missing_speech_s=missed / rate,
                unknown_reference_s=float((ref_speech & speech & (online == 0)).sum()) / rate,
                extra_speech_s=float((~ref_speech & speech).sum()) / rate,
                reference_overlap_s=int((reference_active >= 2).sum()) / rate,
                overlap_agreement_s=int((overlap & (reference_active >= 2)).sum()) / rate,
                different_time_pct=round(100 * different / count, 3) if count else None,
                single_speaker_different_pct=round(100 * (count - single_match) / count, 3) if count else None,
                reference_words=reference_words, same_word_pct=round(100 * matched / reference_words, 3)
                if reference_words else None, same_reference_switches=same_reference_switches,
                mixed_before=mixed(original), mixed_after=mixed(rows))
