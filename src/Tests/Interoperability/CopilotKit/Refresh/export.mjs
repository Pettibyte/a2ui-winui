import { exportA2UICatalog, standardUI } from "@copilotkit/react-core/v2/generative-ui";
import { writeFileSync } from "node:fs";

const catalog = exportA2UICatalog(standardUI);
writeFileSync("standard-catalog.json", JSON.stringify(catalog, null, 2) + "\n");
console.log(catalog.catalogId, Object.keys(catalog), Object.keys(catalog.components ?? {}).length);
