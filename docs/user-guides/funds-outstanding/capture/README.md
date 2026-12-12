# Regenerating the guide screenshots

Run only against a throwaway copy of the database, never live:
copy finocore_db, clear HangFire and SMS, give demo names, and put a test password on users 5 (distributor) and 9 (retailer).
Run the API on 5099 and the preview config `fino-web-uitest` (3220).

Put the test password in `guide-pw.txt` next to these scripts. That file is not committed.

    npm i playwright-core@1.48.2
    node distributor.mjs   # records one demo collection, then captures D1, D3-D8
    node d2.mjs            # D2, fills the transfer form without submitting it
    node retailer.mjs      # R1-R4
    node pdf.mjs           # guide.html -> Funds-Outstanding-Collection-Guide.pdf

The scripts drive Chrome at C:\Program Files\Google\Chrome. Marks are drawn on the real elements, so they follow layout changes.
