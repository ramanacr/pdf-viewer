"""Writes a copy of the sample with one embedded file (note.txt) for the Embedded files and clean copy scenarios. Needs pypdf."""
import sys
from pypdf import PdfReader, PdfWriter

writer = PdfWriter(clone_from=PdfReader(sys.argv[1]))
writer.add_attachment("e2e-attachment.txt", b"Embedded by the e2e fixture.\n")
with open(sys.argv[2], "wb") as f:
    writer.write(f)
