"""Recognition status shared by the window and transcript exports."""


UNHEARD_S = 15  # Longer than any piece a model is given at once. `FeedRow.Unheard` in the window is the same.


def is_incomplete(row):
    return bool(row.get('incomplete') or row.get('failed_chunks') or row.get('empty_chunks'))


def is_unheard(row):
    """A long place without any text, not one missed phrase: it is shown with its end, and nobody is named for it."""
    return row['end'] is not None and row['end'] - row['start'] >= UNHEARD_S and row.get('text') == '' and not row.get('fixed')
