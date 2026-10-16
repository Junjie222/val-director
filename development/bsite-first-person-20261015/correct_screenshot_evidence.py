from pathlib import Path
import json
root=Path(__file__).resolve().parent
file=root/'integration-final/verification.json';doc=json.loads(file.read_text(encoding='utf-8'))
doc.update(Screenshot='Actual WPF controls rendered offscreen; native capture attempts rejected after visual inspection',NativeScreenshotBlock='PrintWindow captured only blank window chrome. BitBlt returned an unrelated desktop region and was rejected and removed; native screen capture cannot reliably target this editor in this execution environment.',NativeScreenshotVerified=False,NativeScreenshotCorrection='Corrected inaccurate automatic success classification after required visual inspection.')
file.write_text(json.dumps(doc,indent=2),encoding='utf-8')
print('Capture evidence corrected; rejected image is excluded from delivery.')
