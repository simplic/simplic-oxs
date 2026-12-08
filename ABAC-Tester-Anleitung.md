# ABAC – Schritt-für-Schritt-Anleitung für das Testing

Stand: 2026-12-01 · Umgebung: dev (`https://dev-oxs.simplic.io`)

Diese Anleitung führt durch einen vollständigen manuellen Test der Zugriffssteuerung (ABAC).
Jeder Schritt sagt, **was** du tust, **welchen Aufruf** du sendest und **was herauskommen muss**.
Weicht ein Ergebnis ab, notiere es mit der Vorlage in Abschnitt 13.

Technische Hintergründe: [`ABAC-Policy-Konzept.md`](ABAC-Policy-Konzept.md) und für Entwickler
[`ABAC-Testing-Guide.md`](ABAC-Testing-Guide.md).

---

## 1. Was ist ABAC? (in 2 Minuten)

ABAC legt pro Organisation fest, **wer welche Daten lesen darf**. Das geschieht über **Policies**.

| Begriff | Bedeutung | Beispiel |
|---|---|---|
| **Policy** | Ein Paket von Regeln für eine Organisation | `contacts-read` |
| **Regel (Rule)** | Ein Eintrag: *erlauben* (`allow`) oder *verbieten* (`deny`) | „Owner und Admin dürfen Kontakte lesen“ |
| **Action** | Was erlaubt bzw. verboten wird. Schema: `oxs:{datentyp}:read` | `oxs:contact.contact:read`, `oxs:logistics.shipment:read` |
| **Wildcard** | `*` steht für „alles darunter“ | `oxs:logistics.*` = alle Logistics-Daten |
| **Subject-Bedingung** (`subjectJson`) | **Für wen** gilt die Regel (Rolle, Team) | `{"roles":{"$in":["owner","admin"]}}` |
| **Ressourcen-Bedingung** (`resourceJson`) | **Für welche Datensätze** gilt die Regel | `{"name":{"$eq":"AbacTest Region"}}` |
| **Feld-Mapping** | Macht ein Datenfeld für Ressourcen-Bedingungen nutzbar | Feld `name` → Datenbankfeld `Name` |

**Die vier Grundregeln, die du testest:**

1. **Ohne Policy darf jeder alles.** Eine Organisation ohne Policy verhält sich wie vor ABAC.
2. **Zero Trust:** Sobald die Organisation **eine** Policy hat, ist **alles verboten, was nicht ausdrücklich erlaubt ist**.
   Das gilt auch für Datentypen, an die beim Schreiben der Policy niemand gedacht hat.
3. **Verbot schlägt Erlaubnis:** Treffen `allow` und `deny` auf dieselbe Person und dieselben Daten, gilt `deny`.
4. **Der Owner kann sich nicht aussperren:** Die Rolle `owner` kann die Policy-Verwaltung immer aufrufen, auch wenn eine Policy alles verbietet.

**Wie schnell wirken Änderungen?**

| Änderung | Wirkt nach |
|---|---|
| Policy anlegen, ändern oder löschen | wenige Sekunden |
| Rolle oder Team eines Benutzers ändern | bis zu **30 Sekunden** (kein neuer Login nötig) |
| Feld-Mapping ändern (Suche) | wenige Sekunden bis 1 Minute (Neuindizierung) |

> **Tipp:** Nach jeder Änderung **5 Sekunden** warten, nach Rollen- oder Team-Änderungen **30 Sekunden**.

**Welche Bereiche sind abgedeckt?**

- **Kontakte**, über die Suche (`/search-api/v2/Search`)
- **Logistics:** alle Lese-Endpunkte (Sendungen, Touren, Planungsregionen, Tags, Ressourcen …), insgesamt 37 Datentypen (siehe Anhang A)

---

## 2. Vorbereitung

### 2.1 Werkzeug
Postman, Insomnia oder `curl`. Alle Aufrufe gehen an `https://dev-oxs.simplic.io`.
Jeder Aufruf braucht den Header `Authorization: Bearer <TOKEN>`; Aufrufe mit Body brauchen
zusätzlich `Content-Type: application/json`.

### 2.2 Test-Benutzer
Du brauchst **eine eigene Test-Organisation**. Nutze nicht die Organisation, mit der andere gerade arbeiten:
Ab Schritt 5 ist dort für alle vieles gesperrt.

| Kürzel | Rolle in der Organisation | Zweck |
|---|---|---|
| **A** | `owner` | verwaltet Policies, Hauptperson |
| **B** | `user` (normales Mitglied) | Gegenprobe ohne Rechte |
| **C** (optional) | `admin` | Test der Admin-Rolle |

Optional legst du in der Organisation ein Team mit dem Namen **`blocked`** an (zunächst ohne Mitglieder).

### 2.3 Token holen
Für jeden Benutzer einmal:

1. `POST /identity-api/v1/Auth/login` mit E-Mail und Passwort
2. `POST /identity-api/v1/Auth/select-organization` mit der Test-Organisation

Den zurückgegebenen Token als **Token A**, **Token B** (und **Token C**) speichern.

> Token sind wie Passwörter: nicht in Tickets, Chats oder Screenshots kopieren.

---

## 3. Ausgangslage prüfen (noch keine Policy)

| # | Wer | Aufruf | Erwartet |
|---|---|---|---|
| 3.1 | A | `GET /identity-api/v1/AbacPolicy` | `[]` (leere Liste). Ist sie nicht leer, siehe Hinweis unten. |
| 3.2 | A | `GET /identity-api/v1/AbacPolicy/rollout` | `"effective": true`, d. h. ohne Policy ist alles erlaubt |
| 3.3 | A | `GET /logistics-api/v2/PlanningRegion/get-all` | **200** |
| 3.4 | B | `GET /logistics-api/v2/PlanningRegion/get-all` | **200** |

> Hat die Organisation schon Policies: Notiere sie (Body speichern!) und lösche sie vor dem Test
> (Abschnitt 12), oder nimm eine andere Organisation.

---

## 4. Testdaten anlegen (als A)

### 4.1 Kontakte
`POST /contact-api/v1/Contact`, z. B. zweimal mit unterschiedlichem Namen und `matchCode`:
```json
{
  "matchCode": "ABACTEST1",
  "address": {
    "companyName": "AbacTest Kontakt 1",
    "street": "Musterweg", "houseNumber": "1",
    "zipcode": "20095", "city": "Hamburg", "countryIso": "DE"
  },
  "primaryEmailAddress": { "email": "abactest1@example.com", "type": "business" }
}
```
Erwartet: **200**. Der E-Mail-Typ muss `business` sein (`work` wird mit 400 abgelehnt).

Danach prüfen (A und B): `GET /search-api/v2/Search?q=AbacTest&dataType=contact.contact`
Erwartet: **200 mit Treffern**. Der Suchbegriff `q` muss mindestens 3 Zeichen haben.

### 4.2 Planungsregionen (Logistics)
`POST /logistics-api/v2/PlanningRegion`, einmal mit jedem Namen:
```json
{ "name": "AbacTest Region",   "hexColor": "#ff0000", "include": [], "exclude": [], "functions": [] }
```
```json
{ "name": "AbacTest Region 2", "hexColor": "#00ff00", "include": [], "exclude": [], "functions": [] }
```
Erwartet: **200**. **Notiere beide `id`s** (im Folgenden `REGION_1` und `REGION_2`).

---

## 5. Erste Policy: Zero Trust erleben

Ziel: Eine Policy, die **nur Kontakte** regelt, sperrt automatisch **alles andere**.

**5.1** Als A: `POST /identity-api/v1/AbacPolicy/validate` mit folgendem Body.
Erwartet: gültig, keine Fehler.

**5.2** Als A: `POST /identity-api/v1/AbacPolicy` mit demselben Body. Erwartet: **200**.
**Notiere die `id`** aus der Antwort (`POLICY_ID`).

```json
{
  "policyId": "abac-test",
  "description": "Testing",
  "rules": [
    { "effect": "allow", "actions": ["oxs:contact.contact:read"],
      "subjectJson": "{\"roles\":{\"$in\":[\"owner\",\"admin\"]}}" },
    { "effect": "deny",  "actions": ["oxs:contact.contact:read"],
      "subjectJson": "{\"teams.name\":{\"$eq\":\"blocked\"}}" }
  ]
}
```

> `subjectJson` und `resourceJson` sind **Text** und enthalten selbst JSON. Die inneren
> Anführungszeichen deshalb mit `\"` schreiben, genau wie im Beispiel.

**5.3** Warte 5 Sekunden und prüfe:

| # | Wer | Aufruf | Erwartet | Warum |
|---|---|---|---|---|
| 5.3a | A | `GET /search-api/v2/Search?q=AbacTest&dataType=contact.contact` | **200 mit Treffern** | Owner darf Kontakte lesen |
| 5.3b | B | gleicher Aufruf | **403** | `user` ist nicht erlaubt |
| 5.3c | A | `GET /logistics-api/v2/PlanningRegion/get-all` | **403** | **Zero Trust:** Logistics ist nicht erlaubt |
| 5.3d | B | gleicher Aufruf | **403** | wie 5.3c |
| 5.3e | A | `GET /identity-api/v1/AbacPolicy` | **200** | Owner kann sich nicht aussperren |
| 5.3f | B | `GET /identity-api/v1/AbacPolicy` | **403** | |

✅ **Bestanden, wenn** 5.3c **403** liefert, obwohl die Policy Logistics gar nicht erwähnt.

---

## 6. Erlauben mit Wildcard

Policies werden mit `PUT` **komplett ersetzt**. Schicke also immer **alle** Regeln mit, nicht nur die neue.

**6.1** Als A: `PUT /identity-api/v1/AbacPolicy/{POLICY_ID}`
```json
{
  "policyId": "abac-test",
  "description": "Testing",
  "rules": [
    { "effect": "allow", "actions": ["oxs:contact.contact:read"],
      "subjectJson": "{\"roles\":{\"$in\":[\"owner\",\"admin\"]}}" },
    { "effect": "deny",  "actions": ["oxs:contact.contact:read"],
      "subjectJson": "{\"teams.name\":{\"$eq\":\"blocked\"}}" },
    { "effect": "allow", "actions": ["oxs:logistics.*"],
      "subjectJson": "{\"roles\":{\"$in\":[\"owner\",\"admin\"]}}" }
  ]
}
```

**6.2** Warte 5 Sekunden und prüfe:

| # | Wer | Aufruf | Erwartet |
|---|---|---|---|
| 6.2a | A | `GET /logistics-api/v2/PlanningRegion/get-all` | **200**, beide Test-Regionen |
| 6.2b | A | `GET /logistics-api/v2/PlanningRegion/{REGION_1}` | **200** |
| 6.2c | A | `GET /logistics-api/v2/TourTag` | **200** |
| 6.2d | B | `GET /logistics-api/v2/PlanningRegion/get-all` | **403** |

> `validate` funktioniert nur für **neue** Policies. Bei einer bestehenden Policy meldet es
> `DuplicatePolicyId`. Das ist bekannt und kein Fehler.

---

## 7. Verbot schlägt Erlaubnis

**7.1** Als A: `PUT /identity-api/v1/AbacPolicy/{POLICY_ID}` mit **allen Regeln aus 6.1** plus dieser vierten Regel:
```json
{ "effect": "deny", "actions": ["oxs:logistics.tour.tag:read"],
  "subjectJson": "{\"roles\":{\"$in\":[\"owner\"]}}" }
```

**7.2** Warte 5 Sekunden und prüfe:

| # | Wer | Aufruf | Erwartet | Warum |
|---|---|---|---|---|
| 7.2a | A | `GET /logistics-api/v2/TourTag` | **403** | `deny` schlägt `oxs:logistics.*` |
| 7.2b | A | `GET /logistics-api/v2/PlanningRegion/get-all` | **200** | Das Verbot gilt nur für Tour-Tags |

**7.3** Entferne die vierte Regel wieder (PUT mit dem Body aus 6.1).

---

## 8. Rollen und Teams live ändern (ohne neuen Login)

Rollen und Teams werden in der normalen Organisations-Verwaltung geändert (Oberfläche oder
Organisations-API). B muss sich **nicht** neu anmelden. **Nach jeder Änderung 30 Sekunden warten.**

| # | Änderung | Aufruf | Erwartet |
|---|---|---|---|
| 8.1 | B bekommt die Rolle `admin` | B: `GET /logistics-api/v2/PlanningRegion/get-all` | **200** (vorher 403) |
| 8.2 | B verliert die Rolle `admin` wieder | gleicher Aufruf | **403** |
| 8.3 | A wird Mitglied im Team `blocked` | A: `GET /search-api/v2/Search?q=AbacTest&dataType=contact.contact` | **403** (Verbot schlägt Erlaubnis) |
| 8.4 | (A noch in `blocked`) | A: `GET /identity-api/v1/AbacPolicy` | **200**, der Owner bleibt Verwalter |
| 8.5 | A wieder aus `blocked` entfernen | Aufruf aus 8.3 | **200** |

---

## 9. Ressourcen-Bedingungen: nur bestimmte Datensätze sperren

Hier sperrst du nicht einen ganzen Datentyp, sondern **einzelne Datensätze anhand eines Feldes**.
Dafür muss das Feld vorher per **Feld-Mapping** bekannt gemacht werden.

**9.1** Als A: `GET /identity-api/v1/AbacFieldMapping`. Ist `fields` leer, weiter mit 9.2.

**9.2** Als A: `PUT /identity-api/v1/AbacFieldMapping`
```json
{ "fields": [
  { "field": "name", "type": "attribute", "securityKey": "name",
    "mongoDbPath": "Name", "jsonPaths": { "": "$.name" } }
] }
```
Erwartet: **200**, `version` ist um 1 höher.

> `PUT` ersetzt **alle** Mappings. Gab es in 9.1 schon Einträge, schicke sie mit.
> Ohne Mapping lehnt die Policy-API eine Ressourcen-Bedingung mit `UnknownResourceField` ab (400).
> Genau das kannst du als Negativtest **vor** 9.2 ausprobieren.

**9.3** Als A: `PUT /identity-api/v1/AbacPolicy/{POLICY_ID}` mit **allen Regeln aus 6.1** plus:
```json
{ "effect": "deny", "actions": ["oxs:logistics.planning_region:read"],
  "subjectJson": "{\"roles\":{\"$in\":[\"owner\"]}}",
  "resourceJson": "{\"name\":{\"$eq\":\"AbacTest Region\"}}" }
```

**9.4** Warte 5 Sekunden und prüfe:

| # | Wer | Aufruf | Erwartet |
|---|---|---|---|
| 9.4a | A | `GET /logistics-api/v2/PlanningRegion/get-all` | **200**, nur **„AbacTest Region 2“** |
| 9.4b | A | `GET /logistics-api/v2/PlanningRegion/{REGION_1}` | **204** (leer), der Datensatz ist unsichtbar |
| 9.4c | A | `GET /logistics-api/v2/PlanningRegion/{REGION_2}` | **200** |

✅ **Bestanden, wenn** die gesperrte Region weder in der Liste noch einzeln sichtbar ist.
Es gibt dabei **kein** 403: Gesperrte Datensätze sind einfach „nicht da“.

---

## 10. Schreiben (Ändern, Löschen, Anlegen)

Anlegen, Ändern und Löschen brauchen das Schreibrecht des Datentyps, z. B. `oxs:logistics.planning_region:write`.
`oxs:logistics.*` enthält es schon. Zum Ändern und Löschen ist zusätzlich das **Leserecht** nötig, weil der Server
den Datensatz vorher liest.

**10.A** Policy-Stand wie nach 9.3:

| # | Wer | Aufruf | Erwartet |
|---|---|---|---|
| 10.1 | A | `PATCH /logistics-api/v2/PlanningRegion/{REGION_1}` mit `{"hexColor":"#0000ff"}` | **400** „Could not find …“, nicht änderbar |
| 10.2 | A | `DELETE /logistics-api/v2/PlanningRegion/{REGION_1}` | **404**, nicht löschbar |
| 10.3 | A | `PATCH /logistics-api/v2/PlanningRegion/{REGION_2}` mit `{"hexColor":"#0000ff"}` | **200** |
| 10.4 | B | `PATCH /logistics-api/v2/PlanningRegion/{REGION_2}` mit `{"hexColor":"#00ff00"}` | **403** |
| 10.5 | B | `DELETE /logistics-api/v2/PlanningRegion/{REGION_2}` | **403** |
| 10.6 | B | `POST /logistics-api/v2/PlanningRegion` (Body wie 4.2, Name „AbacTest B“) | **403**, es wird nichts angelegt |

**10.B** Nur lesen: Als A `PUT /identity-api/v1/AbacPolicy/{POLICY_ID}` mit **allen Regeln aus 6.1** (ohne die Regel aus 9.3) plus:
```json
{ "effect": "deny", "actions": ["oxs:logistics.planning_region:write"],
  "subjectJson": "{\"roles\":{\"$in\":[\"owner\"]}}" }
```
Warte 5 Sekunden und prüfe:

| # | Wer | Aufruf | Erwartet |
|---|---|---|---|
| 10.7 | A | `GET /logistics-api/v2/PlanningRegion/get-all` | **200**, beide Test-Regionen |
| 10.8 | A | `POST /logistics-api/v2/PlanningRegion` (Body wie 4.2, Name „AbacTest A“) | **403** |
| 10.9 | A | `PATCH /logistics-api/v2/PlanningRegion/{REGION_2}` mit `{"hexColor":"#00ff00"}` | **403** |

Danach die Deny-Regel wieder entfernen (PUT mit dem Body aus 6.1).

---

## 11. Bekannte Einschränkungen (kein Bug, bitte nicht melden)

| Thema | Verhalten heute |
|---|---|
| `validate` bei bestehender Policy | meldet `DuplicatePolicyId`, zum Ändern direkt `PUT` verwenden |
| Unbekannte Action-Namen | werden beim Speichern **nicht** abgelehnt (Tippfehler fallen nicht auf!) |
| Suche über alle Typen (`?q=…` ohne `dataType`) | 403 statt leerer Liste, wenn der Benutzer **keinen** Datentyp lesen darf |
| Ändern eines unsichtbaren Datensatzes | 400 „Could not find …“ statt 404 |
| Zugriffe externer API-Keys (Integrationen) | noch nicht getestet. Bei Auffälligkeiten bitte melden |
| Fällt der Identity-Dienst aus | werden neue Anfragen nach ca. 30 Sekunden abgelehnt (gewollt: lieber sperren als falsch freigeben) |

---

## 12. Aufräumen

1. Als A: `DELETE /identity-api/v1/AbacPolicy/{POLICY_ID}`. Ohne Policy hat die Organisation wieder vollen Zugriff (Prüfung: 3.3 und 3.4 liefern 200).
2. Testdaten löschen:
   - `DELETE /logistics-api/v2/PlanningRegion/{REGION_1}` und `{REGION_2}`
   - die Test-Kontakte
3. Feld-Mapping kann bleiben. Zum Entfernen: `PUT /identity-api/v1/AbacFieldMapping` mit `{"fields":[]}`.
4. B die Rolle `admin` und A das Team `blocked` entziehen, falls noch gesetzt.

---

## 13. Abweichung melden

Bitte pro Abweichung:

```
Schritt:        z. B. 7.2a
Benutzer:       A / B / C (Rolle)
Organisation:   <Org-Name, keine Token!>
Aufruf:         GET /logistics-api/v2/TourTag
Policy-Stand:   Body des letzten PUT/POST (ohne Token)
Erwartet:       403
Tatsächlich:    200
Uhrzeit:        2026-12-01 14:05 (wichtig für die Server-Logs)
Gewartet:       ja, 5 s / 30 s
traceId:        aus der Fehlerantwort, falls vorhanden
```

---

## Anhang A: Logistics-Actions

Jede Action steht für das **Lesen** eines Datentyps. Für das **Schreiben** endet sie auf `:write` statt `:read`.
`oxs:logistics.*` umfasst alle. Nur zum Schreiben gibt es `oxs:logistics.billing_line:write` (Abrechnungszeilen in einen
Vorgang übernehmen).

| Bereich | Actions |
|---|---|
| Sendungen | `oxs:logistics.shipment:read`, `oxs:logistics.shipment.status:read`, `oxs:logistics.shipment.tag:read`, `oxs:logistics.shipment.pre_advice:read`, `oxs:logistics.shipment.event_debug_log:read`, `oxs:logistics.shipment_item.status:read`, `oxs:logistics.shipment_template:read` |
| Packstücke | `oxs:logistics.shipping_unit:read`, `oxs:logistics.shipping_unit.status:read`, `oxs:logistics.shipping_unit.tag:read`, `oxs:logistics.loading_aid_type:read` |
| Touren | `oxs:logistics.tour:read`, `oxs:logistics.tour.status:read`, `oxs:logistics.tour.tag:read`, `oxs:logistics.tour_template:read`, `oxs:logistics.empty_tour:read`, `oxs:logistics.estimated_time_of_arrival:read` |
| Zustellung | `oxs:logistics.delivery_attempt:read`, `oxs:logistics.delivery_attempt.status:read`, `oxs:logistics.appointment:read` |
| Planung | `oxs:logistics.planning_region:read`, `oxs:logistics.resource_planning:read`, `oxs:logistics.resource_planning.default:read`, `oxs:logistics.shift:read`, `oxs:logistics.workgroup:read`, `oxs:logistics.department:read` |
| Ressourcen | `oxs:logistics.resource:read`, `oxs:logistics.resource_group:read`, `oxs:logistics.composed_resource:read`, `oxs:logistics.composed_resource.settings:read` |
| Geofencing | `oxs:logistics.geofence:read`, `oxs:logistics.geofence_resource_tracking:read` |
| Abrechnung & Verträge | `oxs:logistics.billing_line.status:read`, `oxs:logistics.transportation_contract:read`, `oxs:logistics.transportation_contract.status:read`, `oxs:logistics.incoterm:read` |

Kontakte: `oxs:contact.contact:read` und `:write`.

## Anhang B: Bausteine für Bedingungen

| Ziel | `subjectJson` / `resourceJson` |
|---|---|
| Rolle ist owner oder admin | `{"roles":{"$in":["owner","admin"]}}` |
| Mitglied im Team „blocked“ | `{"teams.name":{"$eq":"blocked"}}` |
| Feld hat genau diesen Wert | `{"name":{"$eq":"AbacTest Region"}}` |
| Feld hat **nicht** diesen Wert | `{"name":{"$ne":"AbacTest Region"}}` |
| Feld ist einer von mehreren Werten | `{"name":{"$in":["A","B"]}}` |

Ressourcen-Bedingungen funktionieren nur mit Feldern, die im Feld-Mapping stehen (Abschnitt 9).
