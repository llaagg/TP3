# Source this file in Bash to enable completion for tp3 and TP3.CLI.
_tp3_complete()
{
    local cur=${COMP_WORDS[COMP_CWORD]} word command= subcommand=
    local i expecting= positional=0 directory prefix output name candidate
    local -a connection=() candidates=()
    COMPREPLY=()

    for ((i = 1; i < COMP_CWORD; i++)); do
        word=${COMP_WORDS[i]}
        if [[ -n $expecting ]]; then
            [[ $word == = ]] && continue
            case $expecting in
                --host|--profile|--port|--ipc-port|-i|-p)
                    connection+=("$expecting" "$word") ;;
            esac
            expecting=
            continue
        fi
        case $word in
            --host|--profile|--port|--ipc-port|-i|-p|--wait-for-server|-w|--type|log-level)
                expecting=$word; continue ;;
            --enable-emoted|-e)
                if ((i + 1 < COMP_CWORD)) && [[ ${COMP_WORDS[i+1]} == true || ${COMP_WORDS[i+1]} == false ]]; then
                    ((i += 1))
                fi
                continue ;;
            --host=*|--profile=*|--port=*|--ipc-port=*)
                connection+=("$word"); continue ;;
            --wait-for-server=*) continue ;;
            -*) continue ;;
        esac
        if [[ -z $command ]]; then
            command=$word
        elif [[ $command == profile && -z $subcommand ]]; then
            subcommand=$word
        else
            ((positional += 1))
        fi
    done

    if [[ -n $expecting ]]; then
        [[ $expecting == --type && bash == "$cur"* ]] && COMPREPLY=(bash)
        return 0
    fi

    if [[ $cur == -* ]]; then
        candidates=(--host --profile --port --ipc-port -i -p --wait-for-server -w --help -h '-?')
        [[ -z $command ]] && candidates+=(--version)
        [[ $command == list || $command == ls ]] && candidates+=(--enable-emoted -e)
        [[ $command == completion || $command == completestion ]] && candidates+=(--type)
    elif [[ -z $command ]]; then
        candidates=(list ls read run shell profile completion completestion)
    elif [[ $command == profile && -z $subcommand ]]; then
        candidates=(set use list remove)
    elif [[ ( $command == list || $command == ls || $command == read || $command == run ) && $positional == 0 ]]; then
        if [[ $cur == */* ]]; then
            directory=${cur%/*}/
            prefix=${cur##*/}
        else
            directory=
            prefix=$cur
        fi

        # Completion is interactive, so do not inherit a potentially long wait.
        output=$("${COMP_WORDS[0]}" "${connection[@]}" --wait-for-server 1 list --enable-emoted false "${directory:-/}") || return 1
        while IFS= read -r name; do
            [[ -n $name && $name == "$prefix"* ]] && COMPREPLY+=("$directory$name")
        done <<< "$output"
        compopt -o filenames -o nospace
        return 0
    fi

    for candidate in "${candidates[@]}"; do
        [[ $candidate == "$cur"* ]] && COMPREPLY+=("$candidate")
    done
    return 0
}

complete -F _tp3_complete tp3 TP3.CLI
