# ABAC – Testing Guide (Stand 2026-12-02)

Manual end-to-end test of ABAC in a test environment. Concept: [`ABAC-Policy-Konzept.md`](ABAC-Policy-Konzept.md).

Two services filter data with ABAC:
- **Search-v2** filters search hits (contacts and all other indexed data types).
- **Logistics-v2** (since PR #646) filters every read of its 37 organization repositories with
  `oxs:logistics.{type}:read`, e.g. `oxs:logistics.shipment:read`; `oxs:logistics.*` covers all.
  Bus consumers, jobs and internal-key calls are exempt. Writes are only protected indirectly
  (update/delete read first); creating documents is not checked yet. Step-by-step logistics tests:
  [`ABAC-Tester-Anleitung.md`](ABAC-Tester-Anleitung.md) §5–§10.

Search URL: `/search-api/v2/Search` (API version v2). `q` must be at least 3 characters.

Data types in the search index are `{service}.{type}`, e.g. contacts are `contact.contact`. Per
concept §11.4 the read action is `oxs:{dataType}:read`, so contacts need `oxs:contact.contact:read`
(not `oxs:contact:read`). With the wrong action, `dataType=contact` returns 0 hits and
`dataType=contact.contact` returns 403.

The internal endpoints (`internal/AbacSubject/attributes`, `internal/AbacPolicySync/*`) are
service-to-service only (not reachable from outside, internal key required). Testers verify them
indirectly via public endpoints and service logs.

## 0. Config
- Identity, Search-v2, Logistics-v2: the same `Auth__InternalApiKey` pipeline variable (otherwise
  internal calls fail with 401), the same Redis, MongoDB and RabbitMQ.
- Search-v2 and Logistics-v2 (k8s ConfigMap): `InternalHosts__identity: "simplic-oxs-identity"`.
  Scheme (`http`) and API version (`v1`) resolve automatically.
- `appsettings.json` (already in the repos):
  ```json
  "Abac": { "Subject": { "Ttl": "00:00:30" }, "L1": { "Ttl": "00:00:30" },
            "Reindex": { "PollInterval": "00:00:15" } }
  ```
  `Reindex` applies to Search-v2 only.
- Identity: `InternalHosts__organization` set; `Abac:AutoCompile=true`,
  `Abac:Rollout:AllowAllWhenEmpty=true` (orgs without policies keep full access).
- Users in one org: A = `owner`, B = `user`, optionally C = `admin`; optionally a team `blocked`.

## 1. Login
Use the existing auth endpoint and keep a JWT per user. Send `Authorization: Bearer <jwt>` on every call.

## 2. Service-to-service connection
1. DevOps check: same `Auth__InternalApiKey` everywhere; `InternalHosts__identity` in the ConfigMaps.
2. Search-v2 / Logistics-v2 logs must **not** show `Rule-set pull for org … failed` or
   `Identity returned no rule set`.
3. Role lookup: on the first search as A, the logs must **not** show
   `Subject attributes of user … could not be resolved` (host/key wrong) or
   `… is unknown or not a member of org …` (wrong org).

## 3. Baseline (no policy)
1. `GET /identity-api/v1/AbacPolicy/rollout` (A) → `Effective: true`.
2. `GET /search-api/v2/Search?q=test&dataType=contact.contact` (A and B) → **results** (no explicit call
   needed: Identity compiles an empty set on the first pull). The org needs contacts that match `q`;
   if there are none, create a few with `POST /contact-api/v1/Contact` (e.g. company name
   `AbacTest …`, email type `business`) — they are indexed by Search-v2 within seconds.
3. Optional strict mode: as A, `PUT /identity-api/v1/AbacPolicy/rollout` `{"allowAllWhenEmpty":false}`
   → the search returns 403 within ~30 s; reset with `{"allowAllWhenEmpty":null}`.

## 4. Create a policy (as A)
`POST /identity-api/v1/AbacPolicy/validate`, then `POST /identity-api/v1/AbacPolicy`:
```json
{ "policyId": "contacts-read", "description": "Test",
  "rules": [
    { "effect": "allow", "actions": ["oxs:contact.contact:read"],
      "subjectJson": "{\"roles\":{\"$in\":[\"owner\",\"admin\"]}}" },
    { "effect": "deny", "actions": ["oxs:contact.contact:read"],
      "subjectJson": "{\"teams.name\":{\"$eq\":\"blocked\"}}" } ] }
```
`validate` checks a new policy: for an existing `policyId` it reports `DuplicatePolicyId`. To change
an existing policy, use `PUT /identity-api/v1/AbacPolicy/{id}` with the same body.

Check: `GET /identity-api/v1/AbacPolicy/audit` (new SetId); within seconds the Search/Logistics logs show
`ABAC: Synchronized rule set '<SetId>' for org '…' (N policies, store: True, redis: True).`
If Logistics-v2 shows nothing, check `InternalHosts__identity` in its ConfigMap.

Note: once an org has a policy, zero trust applies — everything not allowed is denied, including other
data types and the policy API for `admin` users. The `owner` always keeps access to the policy API
(break-glass, concept §10.3). To let admins manage policies, add a rule allowing `oxs:abac-policy:*`
and `oxs:abac-mapping:*`.

## 5. Field mappings and durable reindex (Search-v2)
1. `GET /identity-api/v1/AbacFieldMapping`; if empty, `POST /identity-api/v1/AbacFieldMapping/import`.
   On dev the static `Abac:CompileContract:FieldMappings` is empty, so the import adds nothing; set
   fields directly with `PUT /identity-api/v1/AbacFieldMapping`, e.g.
   `{"fields":[{"field":"name","type":"attribute","securityKey":"name","mongoDbPath":"Name","jsonPaths":{"":"$.name"}}]}`.
2. The change arrives via RabbitMQ, or trigger it manually with `POST /search-api/v2/SecurityAttributeConfig/sync`
   (A) → `ReindexTriggered: true`. This means the request was stored, not that the reindex has finished.
3. Search-v2 log within ~15 s: `ABAC: Re-materialized security of N documents for organization …`.
   On error: `Re-materializing security failed … retry in …`. Optional with DB access: Mongo
   `search.abac-reindex-requests` (document `_id=orgId` disappears after success; else check `Attempts`/`LastError`).
4. Durability: stop Search-v2 right after the sync and restart it → the request is processed after the restart.
5. `GET /search-api/v2/SecurityAttributeConfig/get-all`; ES documents in `v2-{orgId}` have a `security.*` block.

## 6. Data checks
| Who | Call | Expected |
|---|---|---|
| A | `?q=test&dataType=contact.contact` | Results |
| A | `?q=test` | Results (only data types A may read) |
| B | `?q=test&dataType=contact.contact` | 403 |
| B | `?q=test` | 403 if B may read no data type at all (§11.4); otherwise results without contacts |

Resource condition: add a rule with a `resourceJson` on a mapped field (§5), e.g.
`"resourceJson":"{\"status\":{\"$ne\":\"archived\"}}"` → after activation and reindex, A only sees
matching documents. Note: the contact create API has no `status` field; pick a field that exists
in the field mappings.

## 7. Admin API
| Who | Call | Expected |
|---|---|---|
| A (owner) | `GET /identity-api/v1/AbacPolicy` | 200 (break-glass, even without a matching rule) |
| C (admin) | `GET /identity-api/v1/AbacPolicy` | 403 without an `oxs:abac-policy:*` allow rule, 200 with it |
| B (user) | `GET /identity-api/v1/AbacPolicy` | 403 |

## 8. Live roles and teams (no new login)
1. Give B the role `admin` → contact search allowed within ~30 s.
2. Add A to team `blocked` → contact search 403 within ~30 s (deny wins); the policy API stays reachable for A.

## 9. Fail-closed
Stop Identity and wait more than 30 s → new searches are denied (role lookup fails). Policy rules still
come from Redis or the local store; that's expected.

## 10. Cleanup
As A, delete the test policies (`DELETE /identity-api/v1/AbacPolicy/{id}`). With no policies left, the
rollout fallback applies again and the org has full access.
