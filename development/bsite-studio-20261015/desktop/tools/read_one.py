"""Original single-file bridge; never launches a game or a third-party parser."""
import json
import sys
from demo_inventory import read_metadata
try:
    print(json.dumps(read_metadata(sys.argv[1]),allow_nan=False))
except (ValueError,OSError) as error:
    print(str(error),file=sys.stderr)
    sys.exit(2)
