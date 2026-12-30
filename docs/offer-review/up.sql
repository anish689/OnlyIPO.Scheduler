-- Review only. Quiesce writers before applying. No existing ids or relationships are rewritten.
CREATE TABLE ipo_offer_state (
  ipo_id uuid PRIMARY KEY REFERENCES ipos("Id"),
  isin text CHECK (isin ~ '^IN[A-Z0-9]{9}[0-9]$'),
  opens timestamptz, closes timestamptz,
  listing_clock timestamptz, withdrawn boolean NOT NULL DEFAULT false,
  CHECK (opens IS NULL OR closes IS NULL OR opens <= closes),
  UNIQUE (isin, opens, closes)
);
CREATE TABLE ipo_offer_alias (
  slug text PRIMARY KEY,
  ipo_id uuid NOT NULL REFERENCES ipo_offer_state(ipo_id),
  evidence text NOT NULL CHECK (length(trim(evidence)) > 0)
);
-- Only independently reviewed, offer-specific corrections may replace a known date.
CREATE TABLE ipo_listing_review (
  ipo_id uuid REFERENCES ipo_offer_state(ipo_id),
  issued_at timestamptz NOT NULL,
  listing_date date,
  withdrawn boolean NOT NULL,
  evidence text NOT NULL CHECK (length(trim(evidence)) > 0),
  PRIMARY KEY (ipo_id, issued_at),
  CHECK (withdrawn = (listing_date IS NULL))
);
