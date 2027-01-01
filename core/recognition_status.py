"""Recognition status shared by the window and transcript exports."""


def is_incomplete(row):
    return bool(row.get('incomplete') or row.get('failed_chunks') or row.get('empty_chunks'))
