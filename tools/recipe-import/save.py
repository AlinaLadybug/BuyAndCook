"""Writing a dataset without risking the one already there."""
import os


def replace_text(path, text):
    """A temporary file beside the target takes its place only once it is fully written."""
    temporary = path.with_name(f"{path.name}.tmp")
    try:
        temporary.write_text(text, encoding="utf-8")
        os.replace(temporary, path)
    finally:
        temporary.unlink(missing_ok=True)
