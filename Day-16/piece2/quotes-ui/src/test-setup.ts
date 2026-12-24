// Runs before every spec file (angular.json > test > options > setupFiles).
// AuthService keeps the session in sessionStorage, which jsdom shares across
// the tests of one file: without this, one test's sign-in would leak into
// the next test as an already signed-in user.
beforeEach(() => sessionStorage.clear());
afterEach(() => sessionStorage.clear());
