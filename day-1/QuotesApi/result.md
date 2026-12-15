# Day 1: Collection aggregate, curl evidence

This file records the curl requests and responses for the Collection aggregate, captured in **PowerShell** (`curl.exe`) against the running API.

- API started with: `dotnet run` (from `day-1/QuotesApi`)
- Base URL: `http://localhost:5130`

---


## 1. Create a quote: `201 Created`

```powershell
curl.exe -i -X POST http://localhost:5130/api/quotes -H "Content-Type: application/json" -d "@quote.json"
```

```
HTTP/1.1 201 Created
Content-Type: application/json; charset=utf-8
Date: Tue, 15 Dec 2026 13:31:04 GMT
Server: Kestrel
Location: /api/quotes/56
Transfer-Encoding: chunked

{"id":56,"author":"Prachi","text":"Learning by building."}
```

---

## 2. Add a quote to a collection that does not exist: `404 ProblemDetails`

```powershell
curl.exe -i -X POST http://localhost:5130/api/collections/5/items -H "Content-Type: application/json" -d '{\"quoteId\":56}'
```

```
HTTP/1.1 404 Not Found
Content-Type: application/problem+json
Date: Tue, 15 Dec 2026 13:32:23 GMT
Server: Kestrel
Transfer-Encoding: chunked

{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.5","title":"Collection not found.","status":404,"detail":"Collection 5 does not exist.","traceId":"00-e4169ccbc5f8e1d84b4f8685d5c05171-512f245e5e3a184d-00"}
```

---

## 3. Create a collection: `201 Created` (response DTO)

```powershell
curl.exe -i -X POST http://localhost:5130/api/collections -H "Content-Type: application/json" -d '{\"name\":\"Favourites\",\"ownerId\":1}'
```

```
HTTP/1.1 201 Created
Content-Type: application/json; charset=utf-8
Date: Tue, 15 Dec 2026 13:32:51 GMT
Server: Kestrel
Location: /api/collections/2
Transfer-Encoding: chunked

{"id":2,"name":"Favourites","ownerId":1,"items":[]}
```

---

## 4. Add the quote to the collection: `204 No Content`

```powershell
curl.exe -i -X POST http://localhost:5130/api/collections/2/items -H "Content-Type: application/json" -d '{\"quoteId\":56}'
```

```
HTTP/1.1 204 No Content
Date: Tue, 15 Dec 2026 13:33:12 GMT
Server: Kestrel
```

---

## 5. Add the same quote again (duplicate invariant): `400 ProblemDetails` ⭐

```powershell
curl.exe -i -X POST http://localhost:5130/api/collections/2/items -H "Content-Type: application/json" -d '{\"quoteId\":56}'
```

```
HTTP/1.1 400 Bad Request
Content-Type: application/problem+json
Date: Tue, 15 Dec 2026 13:33:39 GMT
Server: Kestrel
Transfer-Encoding: chunked

{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.1","title":"Collection rule violated.","status":400,"detail":"This quote already exists in the collection.","traceId":"00-34a55ecf1d0a5f3d939951b0c43d82b1-8cc0f68f3ecfc8eb-00"}
```

---

