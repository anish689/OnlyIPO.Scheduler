-- Single reviewed legacy pair, executed only after both rows have been compared to
-- an independent offer record. $1 canonical ID, $2 legacy ID, $3 ISIN, $4 evidence.
-- A zero-row result means HOLD. Never migrate relationships or DELETE either parent.
WITH eligible AS (
  SELECT a."Slug" AS alias, c."Id" AS target
  FROM ipos c JOIN ipo_offer_state s ON s.ipo_id=c."Id"
  JOIN ipos a ON a."Id"=$2
  WHERE c."Id"=$1 AND c."Id"<>a."Id" AND s.isin=$3
    AND btrim($4)<>''
    AND lower(trim(a."CompanyName"))=lower(trim(c."CompanyName"))
    AND c."OpenDate"=a."OpenDate" AND c."CloseDate"=a."CloseDate"
    AND s.opens=c."OpenDate" AND s.closes=c."CloseDate"
    AND NOT EXISTS (SELECT FROM ipo_offer_state p WHERE p.ipo_id=a."Id")
    AND NOT EXISTS (SELECT FROM ipo_offer_alias l WHERE l.slug=c."Slug" AND l.ipo_id<>c."Id")
  FOR UPDATE OF a,c,s
)
INSERT INTO ipo_offer_alias(slug,ipo_id,evidence)
SELECT alias,target,$4 FROM eligible
ON CONFLICT (slug) DO NOTHING
RETURNING ipo_id;
