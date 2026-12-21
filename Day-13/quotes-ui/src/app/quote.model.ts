// Mirrors the JSON that QuotesApi (Day-12/piece2) returns for its Quote entity.
// ASP.NET Core serializes the entity's properties in camelCase.
export interface Quote {
  id: number;
  ownerId: string;
  author: string;
  text: string;
  isDeleted: boolean;
  createdAt: string | null; // UTC ISO string; null for quotes created before the column existed
}
