#!/usr/bin/env bash
set -euo pipefail

source "$(dirname "${BASH_SOURCE[0]}")/../../bin/tp3-completion.bash"

compopt() { :; }
output_names=(services/ 'some folder' config)
tp3()
{
    local expected=${expected_args:?}
    [[ "$*" == "$expected" ]] || {
        printf 'Unexpected CLI arguments: %s\n' "$*" >&2
        return 1
    }
    printf '%s\n' "${output_names[@]}"
}

check()
{
    local expected=$1
    shift
    COMP_WORDS=("$@")
    COMP_CWORD=$((${#COMP_WORDS[@]} - 1))
    _tp3_complete
    [[ ${COMPREPLY[*]} == "$expected" ]] || {
        printf 'Expected <%s>, got <%s>\n' "$expected" "${COMPREPLY[*]}" >&2
        exit 1
    }
}

check 'list ls' tp3 l
check '--host --help' tp3 --h
check 'set' tp3 profile s
check 'completion' tp3 comp
check --type tp3 completion --ty
check bash tp3 completion --type b
expected_args='--wait-for-server 1 list --enable-emoted false --append-directory-slash /'
check /services/ tp3 ls /ser
check 'some folder' tp3 read 'some '
expected_args='--host example --profile phone --port 5001 --wait-for-server 1 list --enable-emoted false --append-directory-slash /services/'
check /services/config tp3 --host example ls --profile phone --port = 5001 /services/c
expected_args='--host=example --profile phone --port=5001 --wait-for-server 1 list --enable-emoted false --append-directory-slash /services/'
check /services/config tp3 --host=example ls --profile phone --port=5001 --enable-emoted false /services/c
check '' tp3 run /services/command argument
check '' tp3 --host example ls --port ''

output_names=('szorung:5000' 'some folder' 'back\slash')
expected_args='--wait-for-server 1 list --enable-emoted false --append-directory-slash /services/remotes/state/szorung:5000/root/'
check '/services/remotes/state/szorung:5000/root/szorung:5000' \
    tp3 list '/services/remotes/state/szorung\:5000/root/szorung\:50'
check '5000' tp3 list /services/remotes/state/szorung : 5000/root/szorung : 50
check '5000' tp3 list /services/remotes/state/szorung : 5000/root/szorung :
check '/services/remotes/state/szorung:5000/root/some folder' \
    tp3 list '"/services/remotes/state/szorung:5000/root/some f'
check '/services/remotes/state/szorung:5000/root/back\slash' \
    tp3 list '/services/remotes/state/szorung\:5000/root/back\\s'
expected_args='--host example:5000 --wait-for-server 1 list --enable-emoted false --append-directory-slash /some folder/'
check '/some folder/szorung:5000' tp3 --host example : 5000 list '/some\ folder/sz'

tp3() { printf 'connection failed\n' >&2; return 1; }
COMP_WORDS=(tp3 ls /)
COMP_CWORD=2
if _tp3_complete; then
    printf 'Expected completion to report the failed listing\n' >&2
    exit 1
fi

printf 'Bash completion tests passed.\n'
