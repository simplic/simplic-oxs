# ABAC – Guide für die Oberfläche

Stand: 2026-12-08 · Umgebung: dev (`https://dev-oxs.simplic.io`)

Für alle, die eine Oberfläche zur Rechteverwaltung bauen. Der Guide beschreibt, was das System kann, welche Aufrufe
es gibt und welche Fehler die Oberfläche verhindern muss.

Testen von Hand: [`ABAC-Tester-Anleitung.md`](ABAC-Tester-Anleitung.md) ·
Hintergründe: [`ABAC-Policy-Konzept.md`](ABAC-Policy-Konzept.md)

> **Vor dem Start:** Auf production gibt es die Policy-API noch nicht. Auf dev lehnen contract, contact und logistics
> bis zum nächsten Deployment jedes Schreiben eines Benutzers mit 403 ab (Fehler im Framework, Korrektur ist unterwegs).

---

## 1. So funktioniert es

Eine Organisation hat **Policies**. Eine Policy enthält **Regeln**. Jede Regel beantwortet vier Fragen:

| Frage | Feld | Beispiel |
|---|---|---|
| Erlauben oder verbieten? | `effect` | `allow` oder `deny` |
| Was? | `actions` | `oxs:contact.contact:read` |
| Wer? (leer = alle) | `subjectJson` | Rolle `admin`, Team `Disposition` |
| Welche Datensätze? (leer = alle) | `resourceJson` | `name` ist „Nord“ |

Entschieden wird so:

1. **Keine Policy vorhanden:** Jeder darf alles (solange `rollout.effective` `true` ist, siehe 3.4).
2. **Mindestens eine Policy vorhanden:** Alles ist verboten, was keine Regel erlaubt. Das gilt auch für Bereiche, die in
   der Policy gar nicht vorkommen.
3. **Verbot schlägt Erlaubnis**, egal in welcher Policy und in welcher Reihenfolge. Die Regeln aller Policies zählen zusammen.

**Lesen und Schreiben:** Pro Datentyp gibt es `:read` und `:write`. `:write` umfasst Anlegen, Ändern und Löschen.
Zum Ändern und Löschen braucht der Benutzer in der Regel auch `:read`.

---

## 2. Wer darf die Oberfläche benutzen?

| Rolle | Zugriff auf die Rechteverwaltung |
|---|---|
| `owner` | immer, keine Policy kann das sperren |
| `admin` | ohne Policy ja; **sobald es eine Policy gibt, nur mit eigener Regel** |
| `member` und andere | nie (403) |

Admins brauchen diese Actions:

| Action | Erlaubt |
|---|---|
| `oxs:abac-policy:read` | Policies, Verlauf und Rollout-Schalter ansehen |
| `oxs:abac-policy:write` | Policies prüfen, anlegen, ändern, löschen |
| `oxs:abac-policy:activate` | Policies neu aktivieren (`compile`) |
| `oxs:abac-mapping:read` / `:write` | Feld-Mappings ansehen / ändern |

`oxs:abac-*` deckt alle ab.

> **Falle:** Legt ein Admin die erste Policy ohne diese Regel an, sperrt er sich selbst aus. Nur der Owner kommt dann
> noch hinein. Die Oberfläche sollte die Regel bei der ersten Policy automatisch hinzufügen.

---

## 3. Die Aufrufe

Jeder Aufruf braucht `Authorization: Bearer <TOKEN>`, und zwar den Token **nach** der Wahl der Organisation
(`POST /identity-api/v1/Auth/select-organization`). Die Organisation steht im Token und wird nirgends mitgeschickt.

### 3.1 Policies (`/identity-api/v1`)

| Aufruf | Zweck |
|---|---|
| `GET /AbacPolicy` | alle Policies |
| `GET /AbacPolicy/{id}` | eine Policy |
| `POST /AbacPolicy/validate` | neue Policy prüfen, ohne zu speichern |
| `POST /AbacPolicy/validate?id={id}` | Änderung an einer bestehenden Policy prüfen |
| `POST /AbacPolicy` | anlegen |
| `PUT /AbacPolicy/{id}` | **komplett ersetzen** |
| `DELETE /AbacPolicy/{id}` | löschen |
| `POST /AbacPolicy/compile` | von Hand neu aktivieren; normalerweise nicht nötig, Speichern aktiviert sofort |
| `GET /AbacPolicy/audit?skip=0&limit=50` | Verlauf, neueste zuerst, höchstens 500 pro Aufruf |

```json
{
  "policyId": "disposition",
  "description": "Rechte der Disposition",
  "rules": [
    {
      "ruleId": "",
      "effect": "allow",
      "actions": ["oxs:logistics.*", "oxs:contact.contact:read"],
      "subjectJson": "{\"teams.id\":{\"$in\":[\"<TEAM-ID>\"]}}",
      "resourceJson": null
    }
  ]
}
```

- `id` ist die technische ID für die URL, `policyId` der Name. Der Name muss in der Organisation eindeutig sein
  (Groß- und Kleinschreibung egal).
- `subjectJson` und `resourceJson` sind **Text mit JSON darin**: beim Senden `JSON.stringify`, beim Lesen `JSON.parse`.
- `ruleId` leer lassen, dann vergibt der Server eine. Beim Ändern die vorhandene `ruleId` mitschicken.
- `PUT` braucht immer **alle** Regeln. Fehlt `description`, wird sie geleert.
- **Es gibt keinen Schutz vor gleichzeitigem Bearbeiten:** Wer zuletzt speichert, gewinnt. Lade die Policy deshalb
  direkt vor dem Speichern neu und warne, wenn sie sich geändert hat.

### 3.2 Auswahllisten (`/organization-api/v1`)

| Aufruf | Liefert |
|---|---|
| `GET /Role/get-all` | Rollen: `owner`, `admin`, `member` |
| `GET /Team/get-all-by-organization` | Teams mit `id`, `name` und `teamMember` (`userId`, `eMail`) |
| `GET /Organization/get-member-list` | Mitglieder mit `userId`, `userEmailAddress`, `roles`, `state` (`0` = aktiv) |

Rollen ändert `PUT /Member/update/{id}` (`roles`), Teams ändern `PUT /Team/add-member/{id}` und
`PUT /Team/remove-member/{id}` (`userId`).

### 3.3 Feld-Mappings (`/identity-api/v1`)

Nur nötig für Regeln, die einzelne Datensätze betreffen (Abschnitt 6).

| Aufruf | Zweck |
|---|---|
| `GET /AbacFieldMapping` | alle Felder; `version: 0` heißt, die Organisation hat noch keine eigenen |
| `PUT /AbacFieldMapping` | **alle** Felder ersetzen |

### 3.4 Rollout-Schalter

`GET /AbacPolicy/rollout` liefert `effective`. Steht es auf `false`, ist ohne Policy **alles verboten** statt alles erlaubt.
Ändern darf es nur der Owner: `PUT /AbacPolicy/rollout` mit `{"allowAllWhenEmpty": true}`, `false` oder `null`
(`null` = Standard übernehmen). Das gehört nicht in die normale Oberfläche, höchstens in einen Expertenbereich.

### 3.5 Wann wirkt eine Änderung?

| Änderung | Wirkt nach |
|---|---|
| Policy gespeichert | wenigen Sekunden |
| Rolle oder Team geändert | bis zu 30 Sekunden, ohne neuen Login |

Nach dem Speichern zum Beispiel anzeigen: „Gespeichert. Die Änderung wirkt in wenigen Sekunden.“

---

## 4. Actions: was man erlauben kann

Aufbau: `oxs:{service}.{datentyp}:read` oder `:write`.

> **Der Server prüft Action-Namen nicht.** Ein Tippfehler wird gespeichert und bewirkt nichts. Die Oberfläche darf
> deshalb kein freies Textfeld anbieten, sondern nur eine feste Liste. Einen Aufruf, der die Liste liefert, gibt es
> noch nicht (Abschnitt 10). Bis dahin gehört sie in die Oberfläche:

| Service | Datentypen (jeweils mit `:read` und `:write`) |
|---|---|
| `contact` | `contact`, `contact_type`, `contact_relation` |
| `contract` | `contract`, `contract.status`, `order`, `order.status`, `order.source`, `external_order`, `shipment_booking`, `unwrapped_item` |
| `logistics` – Sendungen | `shipment`, `shipment.status`, `shipment.tag`, `shipment.pre_advice`, `shipment.event_debug_log`, `shipment_item.status`, `shipment_template` |
| `logistics` – Packstücke | `shipping_unit`, `shipping_unit.status`, `shipping_unit.tag`, `loading_aid_type` |
| `logistics` – Touren | `tour`, `tour.status`, `tour.tag`, `tour_template`, `empty_tour`, `estimated_time_of_arrival` |
| `logistics` – Zustellung | `delivery_attempt`, `delivery_attempt.status`, `appointment` |
| `logistics` – Planung | `planning_region`, `resource_planning`, `resource_planning.default`, `shift`, `workgroup`, `department`, `logistics_hub` |
| `logistics` – Ressourcen | `resource`, `resource_group`, `composed_resource`, `composed_resource.settings` |
| `logistics` – Geofencing | `geofence`, `geofence_resource_tracking` |
| `logistics` – Abrechnung | `billing_line.status`, `transportation_contract`, `transportation_contract.status`, `incoterm`; `billing_line` **nur** `:write` |

`logistics_hub` heißt später eventuell `hub`. Halte die Liste deshalb an einer Stelle.

**Andere Services** (z. B. `erp`, `vehicle`, `document`, `accounting`, `wiki`) prüfen ABAC noch nicht in ihrer eigenen API.
Ihre Daten werden aber schon in der **Suche** gefiltert. Ohne Regel verschwinden sie dort, sobald es eine Policy gibt.
Dafür reicht eine Wildcard wie `oxs:erp.*`.

### Wildcards

`*` steht für beliebigen Text und darf überall stehen, auch mehrfach.

| Action | Wirkung |
|---|---|
| `*` | alles, auch künftige Services |
| `oxs:contact.*` | alles in contact, **Lesen und Schreiben** |
| `oxs:contract.order*` | Achtung: auch `order.status` und `order.source` |
| `oxs:contact.*:read` | alles Lesen in contact, auch künftige Datentypen |
| `oxs:*:read` | alles Lesen in allen Services |
| `oxs:*:write` | alles Schreiben in allen Services |
| `oxs:hr.employee.*:read` | Lesen der Unterdaten von Mitarbeitern, **nicht** `oxs:hr.employee:read` selbst |
| `oxs:hr.employee*:read` | Lesen von Mitarbeitern und allen Unterdaten |

„Nur lesen“ für einen ganzen Service: `allow oxs:contact.*:read`. Das geht auch als `allow oxs:contact.*` plus
`deny oxs:contact.*:write`, aber ein Verbot lässt sich später nicht durch eine andere Regel aufheben, auch nicht
für einzelne Benutzer. Nimm deshalb die Erlauben-Variante, wenn es nicht wirklich für alle gelten soll.

> Ein Stern in der Mitte wirkt erst, wenn der jeweilige Service das neue Framework-Paket hat. Ein Service mit
> älterem Paket wendet eine solche Regel nicht an.

---

## 5. Wer: `subjectJson`

| Feld | Inhalt |
|---|---|
| `roles` | Rollen des Benutzers |
| `teams.id` | IDs seiner Teams |
| `teams.name` | Namen seiner Teams |
| `user.id` | Benutzer-ID |
| `user.email` | E-Mail |

| Ziel | `subjectJson` |
|---|---|
| alle Mitglieder | `null` |
| Owner und Admins | `{"roles":{"$in":["owner","admin"]}}` |
| ein oder mehrere Teams | `{"teams.id":{"$in":["<TEAM-ID>"]}}` |
| einzelne Benutzer | `{"user.id":{"$in":["<USER-ID>"]}}` |
| Admins **oder** ein Team | `{"$or":[{"roles":{"$in":["admin"]}},{"teams.id":{"$in":["<TEAM-ID>"]}}]}` |
| Members **und** im Team | `{"$and":[{"roles":{"$in":["member"]}},{"teams.id":{"$in":["<TEAM-ID>"]}}]}` |

- Nimm `teams.id` statt `teams.name` und `user.id` statt `user.email`. Beim Umbenennen eines Teams würde die Regel sonst
  nicht mehr greifen.
- Groß- und Kleinschreibung spielt hier keine Rolle.
- Pro Feld ist nur **ein** Operator erlaubt. Mehrere mit `$and` verbinden.

---

## 6. Welche Datensätze: `resourceJson`

Für die **erste Version der Oberfläche weglassen**. Die meisten Rechte brauchen das nicht, und es gibt Fallen.

Der Feldname ist der Name aus der API, Ebenen mit Punkt getrennt: `name`, `contactId`, `paths.name`, `paths.id`.
Den Pfad in der Datenbank leitet der Server selbst ab (großer Anfangsbuchstabe je Ebene, `id` wird zu `_id`).
Ein Feld-Mapping braucht es nur, wo die Datenbank anders heißt als die API; das pflegen Entwickler.

Zum Beispiel `{"name":{"$in":["Nord","Süd"]}}` oder `{"paths.name":{"$eq":"employee"}}`.

| Falle | Folge für die Oberfläche |
|---|---|
| Die Suche filtert nur Felder mit Mapping. Ohne Mapping verbietet eine Verbots-Regel die Suche für diese Action ganz, eine Freigabe-Regel greift dort nicht. | Hinweis anzeigen, wenn eine Regel Bedingungen hat |
| Ein Feld gilt für **alle** Datentypen der Regel | Das Feld muss in jedem Datentyp der Regel gleich heißen |
| Groß- und Kleinschreibung zählt, anders als bei `subjectJson` | Werte aus einer Liste wählen lassen |
| `$contains` sucht keinen Textteil, sondern einen Eintrag in einer Liste, und funktioniert in der Suche nicht | nicht anbieten |

Gesperrte Datensätze fehlen in Listen einfach, es kommt **kein** 403. Schreiben außerhalb der Bedingungen ergibt 403.

Alle Operatoren: `$eq`, `$ne`, `$in`, `$nin`, `$gt`, `$gte`, `$lt`, `$lte`, `$contains`, `$ncontains`, dazu `$and` und `$or`.

---

## 7. Vorschlag für die Oberfläche

### 7.1 Rechte-Matrix (Hauptansicht)

Links wählt man, **für wen** die Rechte gelten (Rolle, Team oder Benutzer). Rechts stehen die Bereiche:

```
Rechte für:  [ Team: Disposition ▾ ]

Bereich              Kein Zugriff    Lesen    Lesen + Schreiben
▾ Kontakte                            (•)
▾ Logistics
    Sendungen                                        (•)
    Touren                                           (•)
    Transportverträge     (•)
▾ Verträge                (•)

                                     [ Abbrechen ]  [ Speichern ]
```

So wird daraus eine Policy:

- **Eine Policy pro Rolle, Team oder Benutzer**, mit festem Namen wie `ui-role-admin` oder `ui-team-<TEAM-ID>`.
  Daran erkennt die Oberfläche ihre eigenen Policies.
- Eine `allow`-Regel mit allen gewählten Actions.
- „Lesen“ → `:read`. „Lesen + Schreiben“ → `:read` **und** `:write`. „Nur Schreiben“ nicht anbieten.
- „Kein Zugriff“ → **keine** Action, kein `deny`. Sonst überstimmt das Team-Verbot auch die Rechte aus der Rolle.
- Ist nichts gewählt, die Policy löschen: Eine Regel ohne Actions lehnt der Server ab. Ist es die letzte Policy, gilt 7.2.

Rechte addieren sich: Ein Benutzer hat die Rechte seiner Rolle, seiner Teams und seine eigenen. Zeig deshalb an, wenn
ein Bereich schon über eine andere Policy erlaubt ist.

Policies ohne `ui-`-Namen zeigt die Oberfläche nur an oder öffnet sie in einem Experten-Editor. Sie darf sie **nicht
umschreiben**, sonst gehen Bedingungen verloren, die sie nicht kennt.

### 7.2 Zwei Momente, die eine Warnung brauchen

**Erste Policy anlegen:** Ab jetzt ist alles gesperrt, was nicht erlaubt ist. Lege zuerst diese Start-Policy an. Damit
behält jeder den bisherigen Zugriff, und niemand sperrt sich aus:

```json
{
  "policyId": "ui-everyone",
  "description": "Alle dürfen alles (Startpunkt)",
  "rules": [ { "effect": "allow", "actions": ["*"], "subjectJson": null } ]
}
```

Danach die Policies für Rollen und Teams anlegen, darunter eine für Owner und Admins mit `*`. Zum Schluss
`ui-everyone` löschen. **Erst dann gelten die Einschränkungen.** Diesen Schritt als „Rechte scharf schalten“ anbieten.

> `*` gibt Members keinen Zugriff auf die Rechteverwaltung. Dort zählt zusätzlich die Rolle (Abschnitt 2).

**Letzte Policy löschen:** Danach darf wieder **jeder alles** (bei `rollout.effective: false` niemand mehr etwas).
Die Oberfläche muss das deutlich sagen und bestätigen lassen.

### 7.3 „Was darf dieser Benutzer?“

Sehr hilfreich gegen Fehler. Einen Aufruf dafür gibt es noch nicht, die Oberfläche kann es aber selbst berechnen. Die
Funktion kennt die Operatoren der Matrix und meldet alles andere als `unknown`:

```js
const same = (a, b) => String(a).toLowerCase() === String(b).toLowerCase();

const matchesAction = (pattern, action) => pattern.endsWith("*")
  ? action.toLowerCase().startsWith(pattern.slice(0, -1).toLowerCase())
  : same(pattern, action);

// true | false | null (nicht berechenbar)
function matchesSubject(condition, user) {
  const results = Object.entries(condition ?? {}).map(([key, value]) => {
    if (key === "$or" || key === "$and") {
      const parts = value.map(part => matchesSubject(part, user));
      const decisive = key === "$or";
      return parts.includes(decisive) ? decisive : parts.includes(null) ? null : !decisive;
    }
    const own = user[key];
    const [operator, expected] = Object.entries(value)[0];
    if (!own || !["$eq", "$ne", "$in", "$nin"].includes(operator)) return null;
    const hit = own.some(o => [expected].flat().some(e => same(o, e)));
    return operator === "$ne" || operator === "$nin" ? !hit : hit;
  });
  return results.includes(false) ? false : results.includes(null) ? null : true;
}

// "allow" | "partial" (nur bestimmte Datensätze) | "deny" | "unknown"
function decide(policies, action, user, allowAllWhenEmpty) {
  if (policies.length === 0) return allowAllWhenEmpty ? "allow" : "deny";
  const rules = policies.flatMap(p => p.rules)
    .filter(r => r.actions.some(a => matchesAction(a, action)))
    .map(r => ({
      deny: same(r.effect, "deny"),
      partial: Object.keys(JSON.parse(r.resourceJson || "{}")).length > 0,
      match: matchesSubject(JSON.parse(r.subjectJson || "{}"), user),
    }))
    .filter(r => r.match !== false);
  if (rules.some(r => r.deny && !r.partial && r.match)) return "deny";
  if (!rules.some(r => !r.deny)) return "deny";
  if (rules.some(r => r.match === null)) return "unknown";
  return rules.some(r => r.deny) || !rules.some(r => !r.deny && !r.partial) ? "partial" : "allow";
}

decide(policies, "oxs:contact.contact:write", {
  "roles": ["member"], "teams.id": ["<TEAM-ID>"], "teams.name": ["Disposition"],
  "user.id": ["<USER-ID>"], "user.email": ["person@example.com"],
}, rollout.effective);
```

Die Daten kommen aus 3.1, 3.2 und 3.4. Das ist nur eine **Vorschau**, entscheidend ist immer der Server. Er zählt
zusätzlich Rollen, die direkt am Benutzerkonto hängen und nicht in der Mitgliederliste stehen.

### 7.4 Verlauf

`GET /AbacPolicy/audit` liefert `userId`, `action`, `timestamp`, `beforeJson` und `afterJson` (beides Text mit JSON).

- Anzeigen: `policy.create`, `policy.update`, `policy.delete`, `mapping.change`, `mapping.import`, `rollout.change`
- Ausblenden: `set.compile` und `set.activate`, sie entstehen bei jedem Speichern nebenbei
- Den Namen zur `userId` liefert die Mitgliederliste

---

## 8. Fehler anzeigen

`validate` antwortet mit **200**, auch wenn die Policy ungültig ist. Also immer `isValid` prüfen:

```json
{ "isValid": false, "errors": [
  { "code": "UnknownSubjectField", "message": "Subject field 'department' is not supported. …", "path": "rules[0].subject.department" }
] }
```

Beim Speichern kommt derselbe Aufbau mit **400**, oder mit **409**, wenn nur der Name schon vergeben ist.
`path` zeigt auf die Stelle. Beginnt er mit `policies[…]`, liegt der Fehler in einer **anderen** Policy.

Fehlt ein Pflichtfeld ganz (z. B. `policyId` leer), kommt 400 in anderer Form, auch bei `validate`. Dort ist `errors`
ein Objekt statt einer Liste:

```json
{ "title": "Bad Request", "status": 400, "errors": { "PolicyId": ["The PolicyId field is required."] } }
```

| Code | Text für den Benutzer |
|---|---|
| `DuplicatePolicyId` | Dieser Name ist schon vergeben. |
| `RulesRequired` | Die Policy braucht mindestens eine Regel. |
| `ActionsRequired` | Wähle mindestens einen Bereich aus. |
| `UnknownResourceField` | Dieses Feld ist nicht für Bedingungen freigegeben. |
| `InvalidEffect`, `InvalidJson`, `InvalidCondition`, `UnknownSubjectField`, `UnsupportedOperator`, `InvalidOperatorValue`, `InvalidPlaceholder`, `MultipleOperators`, `DuplicateRuleId`, `UnknownAction` | Die Regel ist ungültig. (Fehler der Oberfläche, Details ins Log) |
| `FieldRequired`, `DuplicateField`, `SecurityKeyRequired`, `InvalidFieldType` | nur bei Feld-Mappings |

| Status | Bedeutung in der Rechteverwaltung |
|---|---|
| 401 | nicht angemeldet oder Token abgelaufen |
| 403 | kein Owner oder Admin, oder eine Policy sperrt den Admin |
| 404 | Policy wurde inzwischen gelöscht |

---

## 9. Die übrigen Oberflächen (Kontakte, Sendungen, …)

Mit ABAC kann jeder Aufruf 403 liefern. Dafür sollten alle Masken gerüstet sein:

| Situation | Antwort | Anzeige |
|---|---|---|
| Liste ohne Leserecht | 403 | „Du hast keinen Zugriff auf diesen Bereich.“ Kein Absturz, kein Logout |
| einzelner gesperrter Datensatz | meist 404 oder 204 (leer) | „Nicht gefunden“ |
| Speichern ohne Schreibrecht | 403, nichts wurde gespeichert | „Du darfst das nicht ändern.“ Eingaben stehen lassen |
| Auswahlfeld mit Daten ohne Leserecht, z. B. Kontakt in einer Sendung | 403 | Feld gesperrt zeigen, vorhandenen Wert behalten. Das Speichern soll trotzdem gehen |

Buttons vorab auszublenden geht für normale Benutzer noch nicht, weil sie die Policies nicht lesen dürfen (Abschnitt 10).

---

## 10. Was im Backend noch fehlt

| Fehlt | Nutzen | Bis dahin |
|---|---|---|
| Aufruf „Meine Rechte“ für jeden Benutzer | Menüpunkte und Buttons passend ausblenden | 403 abfangen |
| Aufruf mit allen Actions | Liste muss nicht in der Oberfläche gepflegt werden, Server erkennt Tippfehler | feste Liste aus Abschnitt 4 |
| Bedingungen auf IDs und Datumswerte | „nur eigene Datensätze“ | nicht anbieten |
| Schutz vor gleichzeitigem Speichern | keine verlorenen Änderungen | vor dem Speichern neu laden und vergleichen |

---

## 11. Reihenfolge zum Bauen

1. Policies, Rollen, Teams und Mitglieder laden und anzeigen
2. Rechte-Matrix mit Prüfen und Speichern
3. Start-Policy, „Rechte scharf schalten“ und Warnung beim Löschen der letzten Policy
4. „Was darf dieser Benutzer?“
5. Verlauf
6. Später: Experten-Editor, Feld-Mappings, Bedingungen auf Datensätze

Zum Testen eine **eigene Organisation** verwenden: Die erste Policy kann dort alle anderen aussperren.
