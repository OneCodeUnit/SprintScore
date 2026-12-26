#!/usr/bin/env bash
mkdir -p TestResults
container=$(docker run -d -p 127.0.0.1::8080 application:ci)
cleanup() {
  if (( $? != 0 )); then docker logs "$container" > "$GITHUB_WORKSPACE/TestResults/container.log" 2>&1 || true; fi
  docker rm -f "$container" >/dev/null
}
trap cleanup EXIT
test "$(docker exec "$container" id -u)" -ne 0
export BASE_URL="http://$(docker port "$container" 8080/tcp)"
curl -fsS --retry 15 --retry-delay 2 --retry-all-errors --max-time 5 "$BASE_URL/healthz" >/dev/null
cd tests/e2e
npm install --no-package-lock --prefer-online
npx --no-install playwright-core install --with-deps --only-shell chromium firefox webkit
export SPRINTSCORE_IMAGE=application:ci
node --test voting.test.cjs
