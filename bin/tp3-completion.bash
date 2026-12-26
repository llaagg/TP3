# Source this file in Bash to enable completion for tp3.
_tp3_unquote_word()
{
    local input=$1 char next quote= i
    REPLY=
    for ((i = 0; i < ${#input}; i++)); do
        char=${input:i:1}
        case $quote:$char in
            ":'" | :'"') quote=$char ;;
            "'":\' | '"':\") quote= ;;
            *:\\)
                if [[ $quote != "'" ]] && ((i + 1 < ${#input})); then
                    next=${input:i+1:1}
                    if [[ -z $quote || $next == [\\\"\$\`] || $next == $'\n' ]]; then
                        ((i += 1))
                        [[ $next == $'\n' ]] || REPLY+=$next
                        continue
                    fi
                fi
                REPLY+=$char ;;
            *) REPLY+=$char ;;
        esac
    done
}

_tp3_complete()
{
    local cur word command= subcommand= REPLY
    local i expecting= positional=0 directory prefix output name candidate
    local join_next=0 replacement_raw= replacement_prefix=
    local -a words=() connection=() candidates=()
    COMPREPLY=()

    # Bash treats unquoted colons as word breaks, even inside a path or host.
    for ((i = 0; i <= COMP_CWORD; i++)); do
        word=${COMP_WORDS[i]}
        if ((i > 0)) && [[ -n $word && -z ${word//:/} ]]; then
            words[${#words[@]}-1]+=$word
            join_next=1
            if ((i == COMP_CWORD || i + 1 == COMP_CWORD)); then
                replacement_raw=${words[${#words[@]}-1]}
            fi
        elif ((join_next)); then
            words[${#words[@]}-1]+=$word
            join_next=0
        else
            words+=("$word")
        fi
    done
    _tp3_unquote_word "${words[${#words[@]}-1]}"
    cur=$REPLY
    _tp3_unquote_word "$replacement_raw"
    replacement_prefix=$REPLY

    for ((i = 1; i < ${#words[@]} - 1; i++)); do
        _tp3_unquote_word "${words[i]}"
        word=$REPLY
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
                if ((i + 1 < ${#words[@]} - 1)) && [[ ${words[i+1]} == true || ${words[i+1]} == false ]]; then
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
        [[ $command == completion ]] && candidates+=(--type)
    elif [[ -z $command ]]; then
        candidates=(list ls read run shell profile completion identity)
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
        output=$("${COMP_WORDS[0]}" "${connection[@]}" --wait-for-server 1 list --enable-emoted false --append-directory-slash "${directory:-/}" </dev/null) || return 1
        while IFS= read -r name; do
            if [[ -n $name && $name == "$prefix"* ]]; then
                candidate=$directory$name
                COMPREPLY+=("${candidate:${#replacement_prefix}}")
            fi
        done <<< "$output"
        compopt -o filenames -o nospace
        return 0
    fi

    for candidate in "${candidates[@]}"; do
        [[ $candidate == "$cur"* ]] && COMPREPLY+=("$candidate")
    done
    return 0
}

complete -F _tp3_complete tp3
